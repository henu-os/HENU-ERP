; ═══════════════════════════════════════════════════════════
; HENU ERP — NSIS Custom Installer Script
; Checks for Microsoft Visual C++ 2015-2022 Redistributable (x64)
; (required by native SQLite e_sqlite3.dll on fresh Windows PCs).
; If missing, downloads and silently installs it during setup.
; ═══════════════════════════════════════════════════════════

!macro customInit
  ; Ensure any running HENU ERP / JeevikaERP.exe processes from a previous install are stopped
  ; so locked binaries are replaced cleanly and stale backends do not hold port 5002.
  nsExec::ExecToLog 'taskkill /F /IM "HENU ERP.exe" /T'
  Pop $0
  nsExec::ExecToLog 'taskkill /F /IM "JeevikaERP.exe" /T'
  Pop $0
!macroend

!macro customInstall
  ; Check HKLM\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64 -> Installed == 1
  SetRegView 64
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64" "Installed"
  SetRegView lastused

  ${If} $0 != 1
    DetailPrint "Microsoft Visual C++ 2015-2022 Redistributable (x64) not found. Downloading..."
    NSISdl::download /TIMEOUT=30000 "https://aka.ms/vs/17/release/vc_redist.x64.exe" "$TEMP\vc_redist.x64.exe"
    Pop $1
    ${If} $1 == "success"
      DetailPrint "Installing Microsoft Visual C++ 2015-2022 Redistributable (x64)..."
      ExecWait '"$TEMP\vc_redist.x64.exe" /install /quiet /norestart' $2
      DetailPrint "VC++ Redistributable installer exited with code $2."
      Delete "$TEMP\vc_redist.x64.exe"
    ${Else}
      DetailPrint "Warning: Could not download VC++ Redistributable ($1). Continuing installation..."
    ${EndIf}
  ${Else}
    DetailPrint "Microsoft Visual C++ 2015-2022 Redistributable (x64) is already installed."
  ${EndIf}
!macroend
