// Links the Solar Tweaks icon (launcher\assets\solar.res, made from solar.ico) into the exe, so
// Explorer, shortcuts and the taskbar show it. The MSVC linker takes a compiled .res directly.
fn main() {
    let res = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("..").join("assets").join("solar.res");
    println!("cargo:rerun-if-changed={}", res.display());
    if std::env::var("CARGO_CFG_TARGET_ENV").as_deref() == Ok("msvc") && res.exists() {
        println!("cargo:rustc-link-arg-bins={}", res.display());
    }
}
