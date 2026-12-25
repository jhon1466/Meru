package com.meru;

import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.util.Log;
import java.io.BufferedInputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.Locale;
import java.util.Map;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;

/**
 * The Meru server inside the app. The program travels in assets/meru/server.zip and is unpacked once per version into files/server;
 * the save lives apart, in files/userdata, and an update never touches it. It runs as a child process that ends with the game.
 */
final class Server {
    interface Listener {
        void onMessage(String text);
        void onReady();
        void onError(String text);
    }

    private static final String TAG = "Meru";
    /** Goes up when a new server needs changes in this code or in the launcher, which only come with another APK. */
    private static final int SHELL = 1;
    /** PhoneUpdater.RestartApp: the server asks for the app to start again. */
    private static final int RESTART = 42;
    private static final String URL = "http://127.0.0.1:5757";
    private static Thread keeper;
    private static volatile Listener listener;
    private static volatile boolean ready;

    static String tr(String es, String en) {
        return Locale.getDefault().getLanguage().equals("es") ? es : en;
    }

    static synchronized void start(Context context, Listener l) {
        listener = l;
        if (ready) { l.onReady(); return; }
        if (keeper != null && keeper.isAlive()) return;
        // Android ends the child when the thread that started it ends, so one thread starts it and stays with it.
        keeper = new Thread(() -> keep(context), "Meru-Server");
        keeper.start();
    }

    private static void keep(Context context) {
        File server = new File(context.getFilesDir(), "server");
        File home = new File(context.getFilesDir(), "userdata");
        File log = new File(context.getExternalFilesDir(null), "server.log");
        try {
            unpack(context, server, new File(home, "update/server.zip"));
            addScenes(context, new File(home, "data/scenes"));
        } catch (IOException | PackageManager.NameNotFoundException e) {
            Log.e(TAG, "unpack", e);
            listener.onError(tr("No se pudo preparar el servidor. Revisa que el teléfono tenga espacio libre.\n", "The server could not be prepared. Check that the phone has free space.\n") + e.getMessage());
            return;
        }
        int failures = 0;
        while (true) {
            long began = System.currentTimeMillis();
            try {
                listener.onMessage(tr("Iniciando el servidor…", "Starting the server…"));
                Process process = launch(context, server, home, log);
                boolean up = false;
                for (int i = 0; i < 240 && process.isAlive(); i++) {
                    if (healthy()) { up = true; break; }
                    Thread.sleep(250);
                }
                if (up) {
                    ready = true;
                    listener.onReady();
                } else if (process.isAlive()) {
                    process.destroy();
                }
                int code = process.waitFor();
                Log.w(TAG, "server ended: " + code);
                if (code == RESTART) { restart(context); return; }
            } catch (IOException e) {
                Log.e(TAG, "launch", e);
            } catch (InterruptedException e) {
                return;
            }
            // While the game is open the server comes back by itself, unless it cannot even start.
            boolean wasReady = ready;
            ready = false;
            failures = wasReady && System.currentTimeMillis() - began > 30_000 ? 0 : failures + 1;
            File updated = new File(server, "updated");
            if (failures >= 3 && updated.exists()) {
                // the downloaded server does not work here: back to the one of the APK
                Log.w(TAG, "back to the server of the APK");
                delete(server);
                try { unpack(context, server, updated); failures = 0; continue; } catch (IOException | PackageManager.NameNotFoundException e) { Log.e(TAG, "unpack", e); }
            }
            if (failures >= 3) {
                listener.onError(tr("El servidor no pudo iniciar.\n", "The server could not start.\n") + lastLine(log));
                return;
            }
        }
    }

    private static void restart(Context context) {
        context.startActivity(Intent.makeRestartActivityTask(new ComponentName(context, StartActivity.class)));
        android.os.Process.killProcess(android.os.Process.myPid());
    }

    private static Process launch(Context context, File server, File home, File log) throws IOException {
        File tmp = new File(context.getCacheDir(), "server");
        tmp.mkdirs();
        home.mkdirs();
        // Android only runs programs installed with the app, in its library folder
        ProcessBuilder b = new ProcessBuilder(context.getApplicationInfo().nativeLibraryDir + "/libmeru.so", server.getPath(), "Meru.dll");
        b.directory(server);
        Map<String, String> env = b.environment();
        env.put("HOME", home.getPath());
        env.put("TMPDIR", tmp.getPath());
        env.put("LD_LIBRARY_PATH", server.getPath());
        env.put("SSL_CERT_DIR", new File("/apex/com.android.conscrypt/cacerts").isDirectory() ? "/apex/com.android.conscrypt/cacerts" : "/system/etc/security/cacerts");
        env.put("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT", "1");
        env.put("DOTNET_gcServer", "0");
        env.put("Urls", URL);
        env.put("Meru__Home", home.getPath());
        env.put("Meru__Phone", "true");
        env.put("Meru__Shell", String.valueOf(SHELL));
        env.put("Meru__AutoDeployPlugin", "false");
        env.put("Meru__AutoInstallBepInEx", "false");
        env.put("ConnectionStrings__DefaultConnection", "Data Source=" + new File(home, "meru.db").getPath());
        b.redirectErrorStream(true).redirectOutput(log);
        return b.start();
    }

    private static boolean healthy() {
        try {
            HttpURLConnection c = (HttpURLConnection) new URL(URL + "/meru/health").openConnection();
            c.setConnectTimeout(1000);
            c.setReadTimeout(2000);
            try { return c.getResponseCode() == 200; } finally { c.disconnect(); }
        } catch (IOException e) {
            return false;
        }
    }

    /** From the APK when it has just been installed; otherwise from the update the server downloaded, if there is one. */
    private static void unpack(Context context, File server, File update) throws IOException, PackageManager.NameNotFoundException {
        // Changes with every installed APK, also when two carry the same server
        byte[] version = String.valueOf(context.getPackageManager().getPackageInfo(context.getPackageName(), 0).lastUpdateTime).getBytes(StandardCharsets.UTF_8);
        File mark = new File(server, "version.txt");
        boolean same = mark.exists() && new String(Files.readAllBytes(mark.toPath()), StandardCharsets.UTF_8).equals(new String(version, StandardCharsets.UTF_8));
        if (same && !update.exists()) return;
        if (same) {
            try {
                extract(new FileInputStream(update), server, version, true);
            } catch (IOException e) {
                Log.e(TAG, "update", e); // the server that was there is still whole
                if (!server.exists()) { update.delete(); throw e; }
            }
            update.delete();
            return;
        }
        update.delete();
        extract(context.getAssets().open("meru/server.zip"), server, version, false);
    }

    private static void extract(InputStream source, File server, byte[] version, boolean updated) throws IOException {
        listener.onMessage(tr("Preparando el servidor. Solo pasa una vez por versión…", "Preparing the server. This only happens once per version…"));
        File next = new File(server.getPath() + ".new");
        delete(next);
        String root = next.getCanonicalPath() + File.separator;
        byte[] buffer = new byte[1 << 16];
        try (ZipInputStream zip = new ZipInputStream(new BufferedInputStream(source, 1 << 16))) {
            for (ZipEntry x; (x = zip.getNextEntry()) != null; ) {
                File file = new File(next, x.getName());
                if (!file.getCanonicalPath().startsWith(root)) throw new IOException(x.getName());
                if (x.isDirectory()) { file.mkdirs(); continue; }
                file.getParentFile().mkdirs();
                try (OutputStream out = new FileOutputStream(file)) { for (int n; (n = zip.read(buffer)) > 0; ) out.write(buffer, 0, n); }
            }
        }
        Files.write(new File(next, "version.txt").toPath(), version);
        if (updated) new File(next, "updated").createNewFile();
        delete(server);
        if (!next.renameTo(server)) throw new IOException("rename");
    }

    /** The scenes GM Tools put in the APK. The ones already in the phone stay. */
    private static void addScenes(Context context, File folder) throws IOException {
        String[] names = context.getAssets().list("meru/scenes");
        if (names == null || names.length == 0) return;
        folder.mkdirs();
        for (String name : names) {
            File file = new File(folder, name);
            if (file.exists()) continue;
            File part = new File(folder, name + ".part");
            byte[] buffer = new byte[1 << 16];
            try (InputStream in = context.getAssets().open("meru/scenes/" + name); OutputStream out = new FileOutputStream(part)) { for (int n; (n = in.read(buffer)) > 0; ) out.write(buffer, 0, n); }
            if (!part.renameTo(file)) throw new IOException(name);
        }
    }

    private static void delete(File file) {
        File[] inside = file.listFiles();
        if (inside != null) for (File f : inside) delete(f);
        file.delete();
    }

    private static String lastLine(File log) {
        try {
            String[] lines = new String(Files.readAllBytes(log.toPath()), StandardCharsets.UTF_8).trim().split("\n");
            for (String l : lines) if (l.contains("Exception")) return l.trim();
            return lines[lines.length - 1].trim();
        } catch (IOException e) {
            return "";
        }
    }
}
