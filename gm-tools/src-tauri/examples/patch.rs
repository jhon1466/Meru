//! cargo run --release --example patch -- <official.apk> <meru-android-arm64.zip> <scenes folder> <out.apk> <key folder>
#[path = "../src/apk.rs"]
mod apk;

fn main() {
    let a: Vec<std::path::PathBuf> = std::env::args_os().skip(1).map(Into::into).collect();
    match apk::patch(&a[0], &a[1], &a[2], &a[3], &a[4], |_| {}) {
        Ok(()) => println!("{} {}", apk::PACKAGE, a[3].display()),
        Err(x) => { eprintln!("{x}"); std::process::exit(1) }
    }
}
