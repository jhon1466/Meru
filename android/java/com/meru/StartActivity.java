package com.meru;

import android.app.Activity;
import android.content.Intent;
import android.graphics.Color;
import android.os.Bundle;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;

/** First screen of the patched game: prepares and starts the Meru server of this phone, then opens the game. */
public final class StartActivity extends Activity implements Server.Listener {
    private static final String GAME = "com.kms.muvluv.UnityPlayerActivityOverride";
    private TextView message;
    private Button retry;
    private boolean opened;

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setGravity(Gravity.CENTER);
        box.setPadding(64, 32, 64, 32);
        box.setBackgroundColor(Color.WHITE);
        TextView title = new TextView(this);
        title.setText("Meru");
        title.setTextSize(30);
        title.setTextColor(Color.rgb(0x1f, 0x2a, 0x44));
        title.setGravity(Gravity.CENTER);
        message = new TextView(this);
        message.setTextSize(16);
        message.setTextColor(Color.rgb(0x4a, 0x55, 0x6e));
        message.setGravity(Gravity.CENTER);
        message.setPadding(0, 24, 0, 24);
        retry = new Button(this);
        retry.setText(Server.tr("Reintentar", "Retry"));
        retry.setVisibility(View.GONE);
        retry.setOnClickListener(v -> begin());
        box.addView(title);
        box.addView(message);
        box.addView(retry, new LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT));
        setContentView(box);
        begin();
    }

    private void begin() {
        retry.setVisibility(View.GONE);
        Server.start(getApplicationContext(), this);
    }

    @Override
    public void onMessage(String text) {
        runOnUiThread(() -> message.setText(text));
    }

    @Override
    public void onReady() {
        runOnUiThread(() -> {
            if (opened || isFinishing() || isDestroyed()) return;
            opened = true;
            startActivity(new Intent().setClassName(getPackageName(), GAME));
            finish();
        });
    }

    @Override
    public void onError(String text) {
        runOnUiThread(() -> {
            message.setText(text);
            retry.setVisibility(View.VISIBLE);
        });
    }
}
