//! Turns the official Android APK into the one that plays on the phone's own Meru server. What changes:
//!  - the addresses of the official servers (a Unity asset and the IL2CPP string literals) become http://127.0.0.1:5757
//!  - the Meru server, its launcher and the screen that starts them (files of meru-android-arm64.zip) are added
//!  - AndroidManifest.xml: another package name, so it installs next to the official game; that screen opens first; http is allowed
//! The result is signed (APK Signature Scheme v2) with a key made on this PC: later versions install over the previous one.

use flate2::{read::DeflateDecoder, write::DeflateEncoder, Compression};
use sha2::{Digest, Sha256};
use std::collections::HashMap;
use std::fs::{self, File};
use std::io::{Read, Seek, SeekFrom, Write};
use std::path::Path;

pub const PACKAGE: &str = "com.meru.muvluvgg";
const OFFICIAL_PACKAGE: &str = "com.erolabs.kms.muvluvgg";
const START_ACTIVITY: &str = "com.meru.StartActivity";
const SERVER: &str = "http://127.0.0.1:5757";
const MANIFEST: &str = "AndroidManifest.xml";
const GAME: &str = "lib/arm64-v8a/libil2cpp.so";
const METADATA: &str = "assets/bin/Data/Managed/Metadata/global-metadata.dat";
const ENV_PATH: &[u8] = b"/api/Environment/EnvConfiguration";
/// Whole string literals of the EROLABS SDK, and what they become.
const LITERALS: [(&str, &str); 4] = [
    ("https://ocf.ebuajk.com/conf/v2/config", "/conf/v2/config"),
    ("https://ocf.tujauto.com/conf/v2/config", "/conf/v2/config"),
    ("https://sadpki-portal-v2.ebuajk.com/", "/"),
    ("https://a.hyenadata.net/api/trace/request", "/api/trace/request"),
];

type R<T> = Result<T, String>;
fn e<E: std::fmt::Display>(x: E) -> String {
    x.to_string()
}
fn damaged() -> String {
    "El APK está dañado o incompleto. Descárgalo otra vez.".into()
}
fn unknown(what: &str) -> String {
    format!("Esta versión del APK es distinta a las conocidas ({what}). Hace falta una versión nueva de GM Tools.")
}
fn u16_at(b: &[u8], o: usize) -> R<usize> {
    b.get(o..o + 2).map(|x| u16::from_le_bytes([x[0], x[1]]) as usize).ok_or_else(damaged)
}
fn u32_at(b: &[u8], o: usize) -> R<u32> {
    b.get(o..o + 4).map(|x| u32::from_le_bytes([x[0], x[1], x[2], x[3]])).ok_or_else(damaged)
}

// ---- Reading the zip ----

#[derive(Clone)]
struct Entry {
    name: String,
    method: u16,
    crc: u32,
    packed: u32,
    size: u32,
    offset: u32,
}

struct Apk {
    file: File,
    entries: Vec<Entry>,
}

impl Apk {
    fn open(path: &Path) -> R<Self> {
        let mut file = File::open(path).map_err(e)?;
        let len = file.metadata().map_err(e)?.len();
        let tail_len = len.min(65_557);
        let mut tail = vec![0; tail_len as usize];
        file.seek(SeekFrom::Start(len - tail_len)).map_err(e)?;
        file.read_exact(&mut tail).map_err(e)?;
        let end = tail.windows(4).rposition(|w| w == b"PK\x05\x06").ok_or("El archivo no es un APK, o la descarga está incompleta.")?;
        let (count, dir_len, dir_at) = (u16_at(&tail, end + 10)?, u32_at(&tail, end + 12)?, u32_at(&tail, end + 16)?);
        let mut dir = vec![0; dir_len as usize];
        file.seek(SeekFrom::Start(dir_at as u64)).map_err(e)?;
        file.read_exact(&mut dir).map_err(|_| damaged())?;
        let (mut entries, mut o) = (Vec::with_capacity(count), 0);
        for _ in 0..count {
            if u32_at(&dir, o)? != 0x0201_4b50 {
                return Err(damaged());
            }
            let n = u16_at(&dir, o + 28)?;
            entries.push(Entry {
                name: String::from_utf8_lossy(dir.get(o + 46..o + 46 + n).ok_or_else(damaged)?).into(),
                method: u16_at(&dir, o + 10)? as u16,
                crc: u32_at(&dir, o + 16)?,
                packed: u32_at(&dir, o + 20)?,
                size: u32_at(&dir, o + 24)?,
                offset: u32_at(&dir, o + 42)?,
            });
            o += 46 + n + u16_at(&dir, o + 30)? + u16_at(&dir, o + 32)?;
        }
        Ok(Self { file, entries })
    }

    fn has(&self, name: &str) -> bool {
        self.entries.iter().any(|x| x.name == name)
    }

    /// The file positioned at the entry's packed bytes.
    fn packed(&mut self, x: &Entry) -> R<std::io::Take<&mut File>> {
        let mut head = [0; 30];
        self.file.seek(SeekFrom::Start(x.offset as u64)).map_err(e)?;
        self.file.read_exact(&mut head).map_err(|_| damaged())?;
        let skip = 30 + u16_at(&head, 26)? + u16_at(&head, 28)?;
        self.file.seek(SeekFrom::Start(x.offset as u64 + skip as u64)).map_err(e)?;
        Ok((&mut self.file).take(x.packed as u64))
    }

    fn read(&mut self, x: &Entry) -> R<Vec<u8>> {
        let mut out = Vec::with_capacity(x.size as usize);
        let packed = self.packed(x)?;
        match x.method {
            0 => { let mut p = packed; p.read_to_end(&mut out) }
            8 => DeflateDecoder::new(packed).read_to_end(&mut out),
            _ => return Err(damaged()),
        }
        .map_err(|_| damaged())?;
        if out.len() != x.size as usize || crc32fast::hash(&out) != x.crc {
            return Err(damaged());
        }
        Ok(out)
    }

    fn read_name(&mut self, name: &str) -> R<Vec<u8>> {
        let x = self.entries.iter().find(|x| x.name == name).cloned().ok_or_else(|| format!("Falta {name}."))?;
        self.read(&x)
    }
}

// ---- Writing the zip ----

struct Writer {
    out: File,
    at: u64,
    dir: Vec<u8>,
    count: u16,
}

impl Writer {
    fn put(&mut self, b: &[u8]) -> R<()> {
        self.at += b.len() as u64;
        self.out.write_all(b).map_err(e)
    }

    fn header(&mut self, x: &Entry) -> R<()> {
        let offset = u32::try_from(self.at).map_err(|_| "El APK resultante es demasiado grande.")?;
        let common = |v: &mut Vec<u8>| {
            v.extend(20u16.to_le_bytes());
            v.extend(0x0800u16.to_le_bytes()); // names in UTF-8
            v.extend(x.method.to_le_bytes());
            v.extend([0, 0, 0x21, 0]); // a fixed date
            v.extend(x.crc.to_le_bytes());
            v.extend(x.packed.to_le_bytes());
            v.extend(x.size.to_le_bytes());
            v.extend((x.name.len() as u16).to_le_bytes());
        };
        // Android maps the uncompressed files straight from the APK: they must start at a multiple of 4
        let data_at = self.at as usize + 30 + x.name.len();
        let pad = if x.method == 0 { (4 - data_at % 4) % 4 } else { 0 };
        let mut local = b"PK\x03\x04".to_vec();
        common(&mut local);
        local.extend((pad as u16).to_le_bytes());
        local.extend(x.name.as_bytes());
        local.extend(vec![0; pad]);
        self.dir.extend(b"PK\x01\x02");
        self.dir.extend(20u16.to_le_bytes());
        let mut central = Vec::new();
        common(&mut central);
        self.dir.extend(central);
        self.dir.extend([0; 12]); // extra, comment, disk, attributes
        self.dir.extend(offset.to_le_bytes());
        self.dir.extend(x.name.as_bytes());
        self.count += 1;
        self.put(&local)
    }

    fn add(&mut self, name: &str, data: &[u8], compress: bool) -> R<()> {
        let packed = if compress {
            let mut z = DeflateEncoder::new(Vec::new(), Compression::default());
            z.write_all(data).map_err(e)?;
            z.finish().map_err(e)?
        } else {
            data.to_vec()
        };
        self.header(&Entry { name: name.into(), method: if compress { 8 } else { 0 }, crc: crc32fast::hash(data), packed: packed.len() as u32, size: data.len() as u32, offset: 0 })?;
        self.put(&packed)
    }

    fn copy(&mut self, apk: &mut Apk, x: &Entry) -> R<()> {
        self.header(x)?;
        let n = std::io::copy(&mut apk.packed(x)?, &mut self.out).map_err(e)?;
        if n != x.packed as u64 {
            return Err(damaged());
        }
        self.at += n;
        Ok(())
    }
}

// ---- Addresses ----

/// The Unity asset with the five addresses. Each one keeps its length (the asset stores it), filled with slashes the server ignores.
fn patch_environment(data: &mut [u8]) -> usize {
    let (mut count, mut from) = (0, 0);
    while let Some(i) = find(&data[from..], ENV_PATH) {
        let path = from + i;
        from = path + ENV_PATH.len();
        let Some(start) = data[..path].windows(8).rposition(|w| w == b"https://") else { continue };
        let host = path - start;
        if host > 100 || host < SERVER.len() || !data[start..path].iter().all(u8::is_ascii_graphic) {
            continue;
        }
        data[start..path].fill(b'/');
        data[start..start + SERVER.len()].copy_from_slice(SERVER.as_bytes());
        count += 1;
    }
    count
}

fn find(b: &[u8], what: &[u8]) -> Option<usize> {
    b.windows(what.len()).position(|w| w == what)
}

/// global-metadata.dat: header, then a table of (length, position) of every string literal, then their text.
fn patch_literals(data: &mut [u8]) -> R<()> {
    if u32_at(data, 0)? != 0xFAB1_1BAF || !(27..=31).contains(&u32_at(data, 4)?) {
        return Err(unknown("metadatos"));
    }
    let (table, table_len, text) = (u32_at(data, 8)? as usize, u32_at(data, 12)? as usize, u32_at(data, 16)? as usize);
    let mut left: HashMap<&[u8], &str> = LITERALS.iter().map(|(a, b)| (a.as_bytes(), *b)).collect();
    for o in (table..table + table_len).step_by(8) {
        let (n, at) = (u32_at(data, o)? as usize, text + u32_at(data, o + 4)? as usize);
        let Some(path) = data.get(at..at + n).and_then(|s| left.remove(s)) else { continue };
        let new = format!("{SERVER}{path}");
        if new.len() > n {
            return Err(unknown("dirección"));
        }
        data[at..at + new.len()].copy_from_slice(new.as_bytes());
        data[o..o + 4].copy_from_slice(&(new.len() as u32).to_le_bytes());
    }
    if left.is_empty() { Ok(()) } else { Err(unknown("direcciones de EROLABS")) }
}

/// resources.arsc: Unity finds its texts by the app's package name, so the table carries the new one (a fixed field of 128 letters).
fn patch_resources(data: &mut [u8]) -> R<()> {
    let wide = |s: &str| s.encode_utf16().flat_map(u16::to_le_bytes).collect::<Vec<u8>>();
    let mut old = wide(OFFICIAL_PACKAGE);
    let used = old.len();
    old.resize(256, 0);
    let at = find(data, &old).ok_or_else(|| unknown("recursos"))?;
    data[at..at + used].fill(0);
    let new = wide(PACKAGE);
    data[at..at + new.len()].copy_from_slice(&new);
    Ok(())
}

// ---- AndroidManifest.xml (binary) ----

const NONE: u32 = u32::MAX;
const ANDROID_NS: &str = "http://schemas.android.com/apk/res/android";
const NAME: u32 = 0x0101_0003;
const THEME: u32 = 0x0101_0000;
const LABEL: u32 = 0x0101_0001;
const EXPORTED: u32 = 0x0101_0010;
const ORIENTATION: u32 = 0x0101_001e;
const MIN_SDK: u32 = 0x0101_020c;
const CLEARTEXT: u32 = 0x0101_04ec;
const STRING: u8 = 3;
const BOOLEAN: u8 = 0x12;

#[derive(Clone, Debug, PartialEq)]
struct Attr {
    ns: Option<String>,
    name: String,
    /// Android's number of the attribute (0: none). An element's attributes go in this order.
    id: u32,
    raw: Option<String>,
    kind: u8,
    data: u32,
}

#[derive(Clone, Debug, PartialEq)]
enum Node {
    Namespace { start: bool, prefix: Option<String>, uri: Option<String> },
    Start { ns: Option<String>, name: String, attrs: Vec<Attr> },
    End { ns: Option<String>, name: String },
}

fn attr(name: &str, id: u32, kind: u8, data: u32, raw: Option<&str>) -> Attr {
    Attr { ns: Some(ANDROID_NS.into()), name: name.into(), id, raw: raw.map(Into::into), kind, data }
}

fn read_strings(b: &[u8], at: usize) -> R<Vec<String>> {
    let (head, count, flags, start) = (u16_at(b, at + 2)?, u32_at(b, at + 8)? as usize, u32_at(b, at + 16)?, u32_at(b, at + 20)? as usize);
    let utf8 = flags & 0x100 != 0;
    let mut out = Vec::with_capacity(count);
    for i in 0..count {
        let mut o = at + start + u32_at(b, at + head + 4 * i)? as usize;
        if utf8 {
            let mut size = || -> R<usize> {
                let mut n = *b.get(o).ok_or_else(damaged)? as usize;
                o += 1;
                if n & 0x80 != 0 {
                    n = (n & 0x7f) << 8 | *b.get(o).ok_or_else(damaged)? as usize;
                    o += 1;
                }
                Ok(n)
            };
            size()?;
            let n = size()?;
            out.push(String::from_utf8_lossy(b.get(o..o + n).ok_or_else(damaged)?).into());
        } else {
            let mut n = u16_at(b, o)?;
            o += 2;
            if n & 0x8000 != 0 {
                n = (n & 0x7fff) << 16 | u16_at(b, o)?;
                o += 2;
            }
            let units: Vec<u16> = (0..n).map(|k| u16_at(b, o + 2 * k).map(|x| x as u16)).collect::<R<_>>()?;
            out.push(String::from_utf16_lossy(&units));
        }
    }
    Ok(out)
}

fn read_manifest(b: &[u8]) -> R<Vec<Node>> {
    let (mut strings, mut ids, mut nodes) = (Vec::new(), Vec::new(), Vec::new());
    let mut o = u16_at(b, 2)?;
    while o < b.len() {
        let (kind, head, size) = (u16_at(b, o)?, u16_at(b, o + 2)?, u32_at(b, o + 4)? as usize);
        if size < 8 {
            return Err(damaged());
        }
        let text = |i: u32| -> R<Option<String>> { if i == NONE { Ok(None) } else { strings.get(i as usize).cloned().map(Some).ok_or_else(damaged) } };
        match kind {
            0x0001 => strings = read_strings(b, o)?,
            0x0180 => ids = (0..(size - head) / 4).map(|i| u32_at(b, o + head + 4 * i)).collect::<R<Vec<_>>>()?,
            0x0100 | 0x0101 => nodes.push(Node::Namespace { start: kind == 0x0100, prefix: text(u32_at(b, o + 16)?)?, uri: text(u32_at(b, o + 20)?)? }),
            0x0103 => nodes.push(Node::End { ns: text(u32_at(b, o + 16)?)?, name: text(u32_at(b, o + 20)?)?.ok_or_else(damaged)? }),
            0x0102 => {
                let (first, step, count) = (u16_at(b, o + 24)?, u16_at(b, o + 26)?, u16_at(b, o + 28)?);
                let mut attrs = Vec::with_capacity(count);
                for i in 0..count {
                    let a = o + 16 + first + step * i;
                    let name = u32_at(b, a + 4)?;
                    attrs.push(Attr {
                        ns: text(u32_at(b, a)?)?,
                        name: text(name)?.ok_or_else(damaged)?,
                        id: ids.get(name as usize).copied().unwrap_or(0),
                        raw: text(u32_at(b, a + 8)?)?,
                        kind: *b.get(a + 15).ok_or_else(damaged)?,
                        data: u32_at(b, a + 16)?,
                    });
                }
                nodes.push(Node::Start { ns: text(u32_at(b, o + 16)?)?, name: text(u32_at(b, o + 20)?)?.ok_or_else(damaged)?, attrs });
            }
            _ => return Err(unknown("manifiesto")),
        }
        o += size;
    }
    Ok(nodes)
}

fn write_manifest(nodes: &[Node]) -> Vec<u8> {
    // The names of Android's attributes go first, in the same order as their numbers.
    let mut ids: Vec<(u32, String)> = Vec::new();
    for n in nodes {
        if let Node::Start { attrs, .. } = n {
            for a in attrs.iter().filter(|a| a.id != 0) {
                if !ids.contains(&(a.id, a.name.clone())) {
                    ids.push((a.id, a.name.clone()));
                }
            }
        }
    }
    ids.sort();
    let mut strings: Vec<String> = ids.iter().map(|x| x.1.clone()).collect();
    let mut index: HashMap<String, u32> = HashMap::new();
    let mut text = |s: &Option<String>| -> u32 {
        let Some(s) = s else { return NONE };
        *index.entry(s.clone()).or_insert_with(|| {
            strings.push(s.clone());
            strings.len() as u32 - 1
        })
    };
    let mut body = Vec::new();
    let mut chunk = |kind: u16, content: Vec<u8>| {
        body.extend(kind.to_le_bytes());
        body.extend(16u16.to_le_bytes());
        body.extend((content.len() as u32 + 16).to_le_bytes());
        body.extend(1u32.to_le_bytes()); // line
        body.extend(NONE.to_le_bytes()); // comment
        body.extend(content);
    };
    for n in nodes {
        match n {
            Node::Namespace { start, prefix, uri } => chunk(if *start { 0x0100 } else { 0x0101 }, [text(prefix), text(uri)].iter().flat_map(|x| x.to_le_bytes()).collect()),
            Node::End { ns, name } => chunk(0x0103, [text(ns), text(&Some(name.clone()))].iter().flat_map(|x| x.to_le_bytes()).collect()),
            Node::Start { ns, name, attrs } => {
                let mut c: Vec<u8> = [text(ns), text(&Some(name.clone()))].iter().flat_map(|x| x.to_le_bytes()).collect();
                for x in [20u16, 20, attrs.len() as u16, 0, 0, 0] {
                    c.extend(x.to_le_bytes());
                }
                for a in attrs {
                    let name = if a.id != 0 { ids.iter().position(|x| x.0 == a.id && x.1 == a.name).unwrap() as u32 } else { text(&Some(a.name.clone())) };
                    let raw = text(&a.raw);
                    for x in [text(&a.ns), name, raw] {
                        c.extend(x.to_le_bytes());
                    }
                    c.extend([8, 0, 0, a.kind]);
                    c.extend(if a.kind == STRING { raw } else { a.data }.to_le_bytes());
                }
                chunk(0x0102, c);
            }
        }
    }
    let (mut offsets, mut pool) = (Vec::new(), Vec::new());
    for s in &strings {
        offsets.extend((pool.len() as u32).to_le_bytes());
        let units: Vec<u16> = s.encode_utf16().collect();
        if units.len() > 0x7fff {
            pool.extend(((units.len() >> 16) as u16 | 0x8000).to_le_bytes());
        }
        pool.extend((units.len() as u16).to_le_bytes());
        units.iter().for_each(|u| pool.extend(u.to_le_bytes()));
        pool.extend([0, 0]);
    }
    pool.resize(pool.len().next_multiple_of(4), 0);
    let start = 28 + offsets.len() as u32;
    let mut out = Vec::new();
    for x in [0x001c_0001, start + pool.len() as u32, strings.len() as u32, 0, 0, start, 0] {
        out.extend(u32::to_le_bytes(x));
    }
    out.extend(offsets);
    out.extend(pool);
    out.extend(0x0008_0180u32.to_le_bytes());
    out.extend((8 + 4 * ids.len() as u32).to_le_bytes());
    ids.iter().for_each(|x| out.extend(x.0.to_le_bytes()));
    out.extend(body);
    let mut all = 0x0008_0003u32.to_le_bytes().to_vec();
    all.extend((out.len() as u32 + 8).to_le_bytes());
    all.extend(out);
    all
}

fn set(attrs: &mut Vec<Attr>, new: Attr) {
    attrs.retain(|a| a.id != new.id);
    let at = attrs.iter().position(|a| a.id > new.id || a.id == 0).unwrap_or(attrs.len());
    attrs.insert(at, new);
}

fn patch_manifest(b: &[u8]) -> R<Vec<u8>> {
    let mut nodes = read_manifest(b)?;
    for n in &mut nodes {
        let Node::Start { name, attrs, .. } = n else { continue };
        // The package, and the names built from it that two apps cannot share
        for a in attrs.iter_mut() {
            if let Some(s) = a.raw.as_mut().filter(|s| s.starts_with(OFFICIAL_PACKAGE)) {
                *s = s.replacen(OFFICIAL_PACKAGE, PACKAGE, 1);
            }
        }
        // Our screen and the launcher need Android 8
        if name == "uses-sdk" {
            attrs.iter_mut().filter(|a| a.id == MIN_SDK).for_each(|a| a.data = a.data.max(26));
        }
        if name == "application" {
            set(attrs, attr("label", LABEL, STRING, 0, Some("Meru")));
            set(attrs, attr("usesCleartextTraffic", CLEARTEXT, BOOLEAN, NONE, None));
        }
    }
    // The filter that puts the icon in the menu moves from the game's screen to ours
    let launcher = nodes.iter().position(|n| matches!(n, Node::Start { attrs, .. } if attrs.iter().any(|a| a.raw.as_deref() == Some("android.intent.category.LAUNCHER")))).ok_or_else(|| unknown("pantalla de inicio"))?;
    let is = |n: &Node, what: &str, open: bool| match n {
        Node::Start { name, .. } => open && name == what,
        Node::End { name, .. } => !open && name == what,
        _ => false,
    };
    let from = nodes[..launcher].iter().rposition(|n| is(n, "intent-filter", true)).ok_or_else(|| unknown("pantalla de inicio"))?;
    let to = launcher + nodes[launcher..].iter().position(|n| is(n, "intent-filter", false)).ok_or_else(|| unknown("pantalla de inicio"))?;
    let filter: Vec<Node> = nodes.drain(from..=to).collect();
    let application = nodes.iter().position(|n| is(n, "application", true)).ok_or_else(|| unknown("manifiesto"))?;
    let mut ours = vec![Node::Start {
        ns: None,
        name: "activity".into(),
        attrs: vec![
            attr("theme", THEME, 1, 0x0103_0007, None), // Theme.NoTitleBar.Fullscreen
            attr("name", NAME, STRING, 0, Some(START_ACTIVITY)),
            attr("exported", EXPORTED, BOOLEAN, NONE, None),
            attr("screenOrientation", ORIENTATION, 0x10, 6, None), // sideways, like the game
        ],
    }];
    ours.extend(filter);
    ours.push(Node::End { ns: None, name: "activity".into() });
    nodes.splice(application + 1..application + 1, ours);
    Ok(write_manifest(&nodes))
}

// ---- Signature ----

/// The key of this PC: Android only updates an app when the new APK is signed with the same one.
fn signing_key(dir: &Path) -> R<(Vec<u8>, Vec<u8>)> {
    let (key, cert) = (dir.join("key.der"), dir.join("cert.der"));
    if let (Ok(k), Ok(c)) = (fs::read(&key), fs::read(&cert)) {
        return Ok((k, c));
    }
    let pair = rcgen::KeyPair::generate().map_err(e)?;
    let mut params = rcgen::CertificateParams::new(Vec::new()).map_err(e)?;
    params.distinguished_name = rcgen::DistinguishedName::new();
    params.distinguished_name.push(rcgen::DnType::CommonName, "Meru");
    params.not_before = rcgen::date_time_ymd(2024, 1, 1);
    params.not_after = rcgen::date_time_ymd(2099, 1, 1);
    let made = (pair.serialize_der(), params.self_signed(&pair).map_err(e)?.der().to_vec());
    fs::create_dir_all(dir).map_err(e)?;
    fs::write(key, &made.0).map_err(e)?;
    fs::write(cert, &made.1).map_err(e)?;
    Ok(made)
}

fn sized(parts: &[&[u8]]) -> Vec<u8> {
    let mut out = (parts.iter().map(|x| x.len() as u32).sum::<u32>()).to_le_bytes().to_vec();
    parts.iter().for_each(|x| out.extend(*x));
    out
}

/// Signs the finished zip at `path`, whose directory starts at `dir_at`: the signature goes between the files and the directory.
fn sign(path: &Path, dir_at: u64, dir: &[u8], end: &[u8], keys: &Path) -> R<()> {
    const ALGORITHM: [u8; 4] = 0x0201u32.to_le_bytes(); // ECDSA P-256 with SHA-256
    const CHUNK: usize = 1 << 20;
    let (key, cert) = signing_key(keys)?;
    let mut chunks: Vec<u8> = Vec::new();
    let mut count = 0u32;
    let mut add = |data: &[u8]| {
        for c in data.chunks(CHUNK) {
            let mut h = Sha256::new();
            h.update([0xa5]);
            h.update((c.len() as u32).to_le_bytes());
            h.update(c);
            chunks.extend(h.finalize());
            count += 1;
        }
    };
    let mut file = fs::OpenOptions::new().read(true).write(true).open(path).map_err(e)?;
    let (mut left, mut buf) = (dir_at, vec![0; CHUNK]);
    while left > 0 {
        let n = left.min(CHUNK as u64) as usize;
        file.read_exact(&mut buf[..n]).map_err(e)?;
        add(&buf[..n]);
        left -= n as u64;
    }
    add(dir);
    add(end);
    let mut top = Sha256::new();
    top.update([0x5a]);
    top.update(count.to_le_bytes());
    top.update(&chunks);

    let digest = [&ALGORITHM[..], &sized(&[&top.finalize()])].concat();
    let signed = [sized(&[&sized(&[&digest])]), sized(&[&sized(&[&cert])]), sized(&[])].concat();
    let rng = ring::rand::SystemRandom::new();
    let pair = ring::signature::EcdsaKeyPair::from_pkcs8(&ring::signature::ECDSA_P256_SHA256_ASN1_SIGNING, &key, &rng).map_err(|_| "La clave de firma está dañada.")?;
    let signature = pair.sign(&rng, &signed).map_err(|_| "No se pudo firmar el APK.")?;
    let public = rcgen::KeyPair::try_from(key.as_slice()).map_err(e)?.public_key_der();
    let signatures = sized(&[&sized(&[&ALGORITHM, &sized(&[signature.as_ref()])])]);
    let signer = sized(&[&sized(&[&signed]), &signatures, &sized(&[&public])]);
    let v2 = sized(&[&signer]);

    let mut pairs = (v2.len() as u64 + 4).to_le_bytes().to_vec();
    pairs.extend(0x7109_871au32.to_le_bytes());
    pairs.extend(v2);
    let size = (pairs.len() as u64 + 24).to_le_bytes();
    let block = [&size[..], &pairs, &size[..], b"APK Sig Block 42"].concat();
    let mut end = end.to_vec();
    end[16..20].copy_from_slice(&u32::try_from(dir_at + block.len() as u64).map_err(e)?.to_le_bytes());
    file.seek(SeekFrom::Start(dir_at)).map_err(e)?;
    for part in [&block[..], dir, &end] {
        file.write_all(part).map_err(e)?;
    }
    file.flush().map_err(e)
}

// ---- Everything together ----

/// EROLABS' floating button waits at the edge of the screen: one tap brings it out and another opens it. This makes the first one
/// open it: in FloatingButtonStateMachine.HandleClick, "at the edge" (2) goes on to what "brought out" (3) does. If a new version of
/// the game has other code there it stays as it was, with two taps.
fn patch_button(data: &mut [u8]) -> bool {
    // cmp w8,#3; b.eq open; cmp w8,#2; b.ne end; ldr x8,[x0,#0x20]; mov w9,#3; str w9,[x0,#0x10]
    const CODE: [Option<u32>; 7] = [Some(0x7100_0d1f), None, Some(0x7100_091f), None, Some(0xf940_1008), Some(0x5280_0069), Some(0xb900_1009)];
    let mut at = None;
    for (i, start) in data.windows(CODE.len() * 4).enumerate().step_by(4) {
        if CODE.iter().zip(start.chunks_exact(4)).all(|(want, got)| want.is_none_or(|w| got == w.to_le_bytes())) {
            if at.is_some() {
                return false;
            }
            at = Some(i);
        }
    }
    let Some(at) = at else { return false };
    let open = u32::from_le_bytes(data[at + 4..at + 8].try_into().unwrap());
    // b.eq forwards: its distance, counted in instructions from there (1) to the one that changes (4)
    if open & 0xff80_001f != 0x5400_0000 || (open >> 5) & 0x7ffff <= 3 {
        return false;
    }
    let jump = 0x1400_0000 | (((open >> 5) & 0x7ffff) - 3);
    data[at + 16..at + 20].copy_from_slice(&jump.to_le_bytes());
    true
}

/// "ok", or why this file cannot be used.
pub fn check(path: &Path) -> R<()> {
    let mut apk = Apk::open(path)?;
    if !apk.has(MANIFEST) || !apk.has(METADATA) || !apk.has(GAME) {
        return Err("Ese archivo no es el APK oficial de Muv-Luv Girls Garden X.".into());
    }
    let ours = |s: &str| s.starts_with(PACKAGE);
    if read_manifest(&apk.read_name(MANIFEST)?)?.iter().any(|n| matches!(n, Node::Start { name, attrs, .. } if name == "manifest" && attrs.iter().any(|a| a.raw.as_deref().is_some_and(ours)))) {
        return Err("Ese APK ya está parcheado. Elige el oficial.".into());
    }
    Ok(())
}

/// `scenes`: folder with the scenes of this PC, so the phone has them from the start.
pub fn patch(input: &Path, payload: &Path, scenes: &Path, output: &Path, keys: &Path, mut progress: impl FnMut(f64)) -> R<()> {
    check(input)?;
    let mut apk = Apk::open(input)?;
    let mut extra = Apk::open(payload)?;
    let tmp = output.with_extension("part");
    let mut w = Writer { out: File::create(&tmp).map_err(e)?, at: 0, dir: Vec::new(), count: 0 };
    let total = apk.entries.iter().map(|x| x.packed as f64).sum::<f64>().max(1.0);
    let (mut done, mut addresses, mut dex) = (0.0, 0, 1);
    for x in apk.entries.clone() {
        done += x.packed as f64;
        if x.name.starts_with("META-INF/") && [".SF", ".RSA", ".EC", ".MF"].iter().any(|s| x.name.ends_with(s)) {
            continue;
        }
        if x.name.starts_with("classes") && x.name.ends_with(".dex") {
            dex += 1;
        }
        match x.name.as_str() {
            MANIFEST => { let m = patch_manifest(&apk.read(&x)?)?; w.add(MANIFEST, &m, true)?; }
            // Android requires it uncompressed
            "resources.arsc" => { let mut r = apk.read(&x)?; patch_resources(&mut r)?; w.add("resources.arsc", &r, false)?; }
            METADATA => { let mut m = apk.read(&x)?; patch_literals(&mut m)?; w.add(METADATA, &m, true)?; }
            GAME => { let mut g = apk.read(&x)?; if patch_button(&mut g) { w.add(GAME, &g, x.method == 8)? } else { w.copy(&mut apk, &x)? } }
            n if n.starts_with("assets/bin/Data/") && x.size < 100_000 => {
                let mut data = apk.read(&x)?;
                let found = patch_environment(&mut data);
                addresses += found;
                if found > 0 { w.add(n, &data, x.method == 8)? } else { w.copy(&mut apk, &x)? }
            }
            _ => w.copy(&mut apk, &x)?,
        }
        progress(done / total * 85.0);
    }
    if addresses == 0 {
        return Err(unknown("servidores del juego"));
    }
    w.add(&format!("classes{dex}.dex"), &extra.read_name("classes.dex")?, true)?;
    w.add("lib/arm64-v8a/libmeru.so", &extra.read_name("libmeru.so")?, true)?;
    // already compressed
    w.add("assets/meru/server.zip", &extra.read_name("server.zip")?, false)?;
    w.add("assets/meru/version.txt", &extra.read_name("version.txt")?, false)?;
    for file in fs::read_dir(scenes).into_iter().flatten().flatten() {
        let name = file.file_name().to_string_lossy().into_owned();
        if name.strip_suffix(".bin").is_some_and(|n| !n.is_empty() && n.bytes().all(|c| c.is_ascii_digit())) {
            w.add(&format!("assets/meru/scenes/{name}"), &fs::read(file.path()).map_err(e)?, false)?;
        }
    }
    progress(92.0);
    let (dir_at, dir, count) = (w.at, std::mem::take(&mut w.dir), w.count);
    drop(w);
    let mut end = b"PK\x05\x06\0\0\0\0".to_vec();
    end.extend(count.to_le_bytes());
    end.extend(count.to_le_bytes());
    end.extend((dir.len() as u32).to_le_bytes());
    end.extend((dir_at as u32).to_le_bytes());
    end.extend([0, 0]);
    sign(&tmp, dir_at, &dir, &end, keys)?;
    let _ = fs::remove_file(output);
    fs::rename(&tmp, output).map_err(e)?;
    progress(100.0);
    Ok(())
}
