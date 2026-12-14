; ─────────────────────────────────────────────────────────────────────────────
;  Remove an existing install before installing, and keep the user's data.
;  Shared by every Vault Guard Inno Setup script (installer/setup.iss and installers/*.iss).
;
;  Before #include-ing this file, define:
;    UpgradeAppId        the script's AppId with single braces, e.g. "{6E4A2C3B-...}"
;    UpgradeExeName      (optional) the app's exe, closed first so its files aren't locked
;    UpgradeMsiCode      (optional) UpgradeCode of an MSI build of the same app, removed too
;  then call VgRemovePreviousVersions() in PrepareToInstall, once the install is going ahead.
;
;  What it removes: the old program files, through the old version's own uninstaller run silently, for both
;  an "all users" and a "just me" install, plus the MSI build if there is one.
;  What it keeps: the vault database, settings and keys. The desktop app keeps them in %LocalAppData%\VaultGuard,
;  outside the install folder, and uninstallers only delete files they installed, so a database or App_Data
;  folder created inside the install folder (the API's) stays too. Config files the installers put in the
;  install folder are marked uninsneveruninstall. And because uninstallers of earlier versions ask
;  "remove your data?", the data is copied aside before each one runs and anything missing is put back.
; ─────────────────────────────────────────────────────────────────────────────

[Code]
#ifdef UpgradeMsiCode
function VgMsiEnumRelatedProducts(lpUpgradeCode: String; dwReserved: DWORD; iProductIndex: DWORD;
  lpProductBuf: String): UINT;
  external 'MsiEnumRelatedProductsW@msi.dll stdcall';
#endif

procedure VgCloseRunningApp();
var
  Code: Integer;
begin
#ifdef UpgradeExeName
  // The vault is saved as it's edited (SQLite), so closing the app loses nothing.
  if Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /T /IM "{#UpgradeExeName}"', '', SW_HIDE,
          ewWaitUntilTerminated, Code) then
    Log('Closed running {#UpgradeExeName} (taskkill exit ' + IntToStr(Code) + ').');
#endif
end;

// ── Data safety net ──
// Uninstallers of earlier versions ask "remove your data?" and delete it on Yes (plain message boxes, which
// a silent uninstall still shows). So before running one, copy the data aside; afterwards copy back anything
// that went missing (never overwriting what's there), then drop the copy.
var
  VgBackupRoot: String;
  VgBackupCount: Integer;
  VgBackupFrom, VgBackupTo: TArrayOfString;

function VgRobocopy(Src, Dst, Params: String): Boolean;
var
  Code: Integer;
begin
  // robocopy exit codes below 8 mean success (0 = nothing to copy).
  Result := Exec(ExpandConstant('{sys}\robocopy.exe'), '"' + Src + '" "' + Dst + '" ' + Params + ' /R:1 /W:1 /NP /NFL /NDL /NJH /NJS',
                 '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code < 8);
end;

procedure VgBackup(Src, Files: String; Recurse: Boolean);
var
  Dst, Params: String;
begin
  if not DirExists(Src) then Exit;
  if VgBackupRoot = '' then
    VgBackupRoot := ExpandConstant('{localappdata}\VaultGuard-upgrade-backup\') + GetDateTimeString('yyyymmdd-hhnnss', #0, #0);
  Dst := VgBackupRoot + '\' + IntToStr(VgBackupCount);
  Params := Files;
  if Recurse then Params := Params + ' /E';
  if VgRobocopy(Src, Dst, Params) then
  begin
    SetArrayLength(VgBackupFrom, VgBackupCount + 1);
    SetArrayLength(VgBackupTo, VgBackupCount + 1);
    VgBackupFrom[VgBackupCount] := Dst;
    VgBackupTo[VgBackupCount] := Src;
    VgBackupCount := VgBackupCount + 1;
    Log('Backed up ' + Src + ' to ' + Dst);
  end
  else
    Log('Could not back up ' + Src);
end;

procedure VgBackupData(InstallDir: String);
begin
  VgBackup(ExpandConstant('{localappdata}\VaultGuard'), '', True);
  VgBackup(ExpandConstant('{userappdata}\VaultGuard'), '', True);
  if InstallDir <> '' then
  begin
    // A database, keys or config kept inside the install folder (the API's default).
    VgBackup(InstallDir, '*.db *.db-wal *.db-shm *.sqlite appsettings*.json', False);
    VgBackup(InstallDir + '\App_Data', '', True);
  end;
end;

procedure VgRestoreData();
var
  I: Integer;
  AllOk: Boolean;
begin
  AllOk := True;
  for I := 0 to VgBackupCount - 1 do
    // /XC /XN /XO: only files that are missing now, so nothing current is overwritten.
    if not VgRobocopy(VgBackupFrom[I], VgBackupTo[I], '/E /XC /XN /XO') then
    begin
      AllOk := False;
      Log('Could not restore ' + VgBackupTo[I] + '; the copy is kept in ' + VgBackupFrom[I]);
    end;
  if (VgBackupRoot <> '') and AllOk then
    DelTree(VgBackupRoot, True, True, True);
  VgBackupRoot := '';
  VgBackupCount := 0;
end;

// Runs one install's uninstaller silently. True when there was one to run.
function VgUninstallFrom(RootKey: Integer; RootName: String): Boolean;
var
  Key, Cmd, Dir: String;
  Code: Integer;
begin
  Result := False;
  Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#UpgradeAppId}_is1';
  if not RegQueryStringValue(RootKey, Key, 'UninstallString', Cmd) or (Cmd = '') then Exit;
  Cmd := RemoveQuotes(Cmd);
  if not FileExists(Cmd) then
  begin
    Log('Previous version listed under ' + RootName + ' but its uninstaller is gone: ' + Cmd);
    Exit;
  end;
  Result := True;
  if not RegQueryStringValue(RootKey, Key, 'InstallLocation', Dir) then Dir := '';
  Dir := RemoveBackslashUnlessRoot(RemoveQuotes(Dir));
  VgBackupData(Dir);
  Log('Removing the previous version (' + RootName + '): ' + Cmd);
  if Exec(Cmd, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Log('Previous version removed (exit ' + IntToStr(Code) + ').')
  else
    Log('Could not run the previous uninstaller (error ' + IntToStr(Code) + '); installing over it instead.');
  VgRestoreData();
end;

#ifdef UpgradeMsiCode
procedure VgUninstallMsiBuilds();
var
  Buf, ProductCode: String;
  Code, Tries: Integer;
  Ok: Boolean;
begin
  // An MSI build of the same app (different technology, so Windows would otherwise keep both).
  for Tries := 1 to 3 do
  begin
    Buf := StringOfChar(' ', 39);
    if VgMsiEnumRelatedProducts('{#UpgradeMsiCode}', 0, 0, Buf) <> 0 then Break;
    ProductCode := Copy(Buf, 1, 38);
    Log('Removing the MSI-installed version ' + ProductCode);
    VgBackupData('');
    Ok := Exec(ExpandConstant('{sys}\msiexec.exe'), '/x ' + ProductCode + ' /passive /norestart', '', SW_SHOW,
                ewWaitUntilTerminated, Code) and ((Code = 0) or (Code = 3010));
    VgRestoreData();
    if not Ok then
    begin
      Log('MSI removal ended with ' + IntToStr(Code) + '; leaving it.');
      Break;
    end;
  end;
end;
#endif

procedure VgRemovePreviousVersions();
var
  Found: Boolean;
begin
  VgCloseRunningApp();
  // "All users" and "just me" installs are listed in different places; remove whichever exist.
  Found := VgUninstallFrom(HKLM, 'all users');
  if IsWin64 then
    Found := VgUninstallFrom(HKLM64, 'all users, 64-bit view') or Found;
  Found := VgUninstallFrom(HKCU, 'just me') or Found;
#ifdef UpgradeMsiCode
  VgUninstallMsiBuilds();
#endif
  if not Found then Log('No previous version found.');
end;
