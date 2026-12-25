fn main() {
    println!("cargo:rerun-if-changed=icons/icon.ico");
    // scripts/build-release.ps1 bakes the version in; the self-updater compares against it.
    println!("cargo:rerun-if-env-changed=MERU_BUILD_VERSION");
    let mut attributes = tauri_build::Attributes::new();
    // The published app asks for administrator rights when it opens. Debug builds and tests do not, so they can run by themselves.
    if std::env::var("PROFILE").as_deref() == Ok("release") {
        attributes = attributes.windows_attributes(tauri_build::WindowsAttributes::new().app_manifest(ADMIN_MANIFEST));
    }
    tauri_build::try_build(attributes).expect("tauri build");
}

/// Tauri's default manifest plus requireAdministrator.
const ADMIN_MANIFEST: &str = r#"<assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
  <dependency>
    <dependentAssembly>
      <assemblyIdentity type="win32" name="Microsoft.Windows.Common-Controls" version="6.0.0.0" processorArchitecture="*" publicKeyToken="6595b64144ccf1df" language="*" />
    </dependentAssembly>
  </dependency>
  <trustInfo xmlns="urn:schemas-microsoft-com:asm.v3">
    <security>
      <requestedPrivileges>
        <requestedExecutionLevel level="requireAdministrator" uiAccess="false" />
      </requestedPrivileges>
    </security>
  </trustInfo>
</assembly>"#;
