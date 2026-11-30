; Edamichi のインストーラ (Inno Setup 6)。tools/pack.ps1 から ISCC で作る。
;
; 中身は Velopack の Setup.exe (vpk pack の出力) だけで、それを --installto <選んだフォルダ> --silent で実行する。
; Inno Setup はインストール先を選ぶ画面 (ウィザード) のためだけに使い、インストールの実体・更新・アンインストールは Velopack が行う
; (アンインストールは「アプリと機能」の Edamichi から。Inno Setup のアンインストーラは作らない)。
;
; 管理者の権限は使わない (更新を管理者の確認なしで入れられるよう、ユーザーが書き込めるフォルダにだけ入れる)。
; 既定のインストール先は %LOCALAPPDATA%\Programs\Edamichi (%LOCALAPPDATA%\Edamichi はアプリのデータ (WebView2・アバター) の置き場所なので使わない)。
; Velopack はアンインストールのときインストール先のフォルダごと消すので、中身のあるフォルダは選べないようにする。
;
; ISCC に渡す定義: /DAppVersion=0.5.0 /DVelopackSetup=<Edamichi-win-Setup.exe のパス> /DOutputDir=<出力先> /DIconFile=<.ico>

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef VelopackSetup
  #error VelopackSetup (vpk pack が作った Edamichi-win-Setup.exe のパス) を /DVelopackSetup=... で指定してください
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\installer"
#endif
#ifndef IconFile
  #define IconFile "..\src\Edamichi\Assets\Edamichi.ico"
#endif
; Velopack の packId (vpk pack -u)。アプリと機能のキー・既定のインストール先の名前
#define PackId "Edamichi"

[Setup]
AppId={{58244F3F-2FAF-49AE-A229-7F6D1A3170EC}
AppName=Edamichi
AppVersion={#AppVersion}
AppVerName=Edamichi {#AppVersion}
AppPublisher=kleusbalut
AppPublisherURL=https://github.com/kleusbalut/Edamichi
AppSupportURL=https://github.com/kleusbalut/Edamichi/issues
AppUpdatesURL=https://github.com/kleusbalut/Edamichi/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName=Edamichi
VersionInfoDescription=Edamichi Setup
DefaultDirName={code:DefaultInstallDir}
; フォルダを「参照」で選んだとき、選んだフォルダの下に Edamichi を足す (ほかのファイルと混ざらないように)
AppendDefaultDirName=yes
DirExistsWarning=no
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
; インストールの実体は Velopack。Inno Setup 側にはアンインストーラも「アプリと機能」の項目も作らない
Uninstallable=no
CreateUninstallRegKey=no
OutputDir={#OutputDir}
OutputBaseFilename=Edamichi-{#AppVersion}-Setup
SetupIconFile={#IconFile}
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
ShowLanguageDialog=auto

[Languages]
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ja.DirNotEmpty=このフォルダにはすでにファイルがあります。%n%nEdamichi はアンインストールのときインストール先のフォルダごと削除するため、空のフォルダか新しいフォルダを指定してください。%n%n%1
en.DirNotEmpty=This folder already contains files.%n%nEdamichi deletes its install folder when it is uninstalled, so choose an empty or new folder.%n%n%1
ja.DirNotWritable=このフォルダには書き込めません。%n%n新しい版に管理者の確認なしで更新できるよう、自分のユーザーで書き込めるフォルダ (例: %2) を指定してください。%n%n%1
en.DirNotWritable=You can't write to this folder.%n%nChoose a folder your user account can write to (for example %2), so Edamichi can update itself without administrator approval.%n%n%1
ja.Installing=Edamichi をインストールしています…
en.Installing=Installing Edamichi…
ja.SetupFailed=インストールできませんでした (終了コード %1)。%n%nログ: %2
en.SetupFailed=Edamichi couldn't be installed (exit code %1).%n%nLog: %2
ja.AlreadyInstalled=Edamichi はすでに次のフォルダにインストールされています。同じフォルダに入れ直します。%n%n%1
en.AlreadyInstalled=Edamichi is already installed in this folder. It will be reinstalled in the same folder.%n%n%1
ja.Launch=Edamichi を起動する
en.Launch=Launch Edamichi

[Files]
Source: "{#VelopackSetup}"; DestDir: "{tmp}"; DestName: "EdamichiVelopackSetup.exe"; Flags: deleteafterinstall; AfterInstall: RunVelopackSetup

[Run]
Filename: "{code:InstalledExe}"; Description: "{cm:Launch}"; Flags: postinstall nowait skipifsilent

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#PackId}';

var
  ExistingDir: String;

{ すでに入っている Edamichi (Velopack が「アプリと機能」に登録したもの) のフォルダ。なければ空 }
function FindExistingInstall(): String;
var
  Dir: String;
begin
  Result := '';
  if RegQueryStringValue(HKCU, UninstallKey, 'InstallLocation', Dir) then
    if (Dir <> '') and DirExists(Dir) then
      Result := RemoveBackslashUnlessRoot(Dir);
end;

function InitializeSetup(): Boolean;
begin
  ExistingDir := FindExistingInstall();
  Result := True;
end;

function DefaultInstallDir(Param: String): String;
begin
  if ExistingDir <> '' then
    Result := ExistingDir
  else
    Result := ExpandConstant('{localappdata}\Programs\{#PackId}');
end;

function InstalledExe(Param: String): String;
begin
  Result := AddBackslash(WizardDirValue()) + 'Edamichi.exe';
end;

{ すでに入っているときは同じフォルダに入れ直す (場所は変えられない。変えたいときはアンインストールしてから) }
function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = wpSelectDir) and (ExistingDir <> '');
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpReady) and (ExistingDir <> '') then
    WizardForm.ReadyMemo.Lines.Insert(0, FmtMessage(CustomMessage('AlreadyInstalled'), [ExistingDir]) + #13#10);
end;

function IsDirEmpty(Dir: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := True;
  if FindFirst(AddBackslash(Dir) + '*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
        begin
          Result := False;
          Break;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

{ 書き込めるか (フォルダを作り、試しにファイルを書いて消す)。作ったフォルダは、確かめたあと消す }
function CanWrite(Dir: String): Boolean;
var
  Probe: String;
  Created: Boolean;
begin
  Created := not DirExists(Dir);
  Result := ForceDirectories(Dir);
  if Result then
  begin
    Probe := AddBackslash(Dir) + '.edamichi-setup-probe';
    Result := SaveStringToFile(Probe, 'probe', False);
    if Result then DeleteFile(Probe);
  end;
  if Created then RemoveDir(Dir);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Dir: String;
begin
  Result := True;
  if CurPageID <> wpSelectDir then Exit;
  Dir := RemoveBackslashUnlessRoot(WizardDirValue());
  if DirExists(Dir) and not IsDirEmpty(Dir) then
  begin
    MsgBox(FmtMessage(CustomMessage('DirNotEmpty'), [Dir]), mbError, MB_OK);
    Result := False;
    Exit;
  end;
  if not CanWrite(Dir) then
  begin
    MsgBox(FmtMessage(CustomMessage('DirNotWritable'), [Dir, ExpandConstant('{localappdata}\Programs\{#PackId}')]), mbError, MB_OK);
    Result := False;
  end;
end;

{ Velopack の Setup.exe で、選んだフォルダに入れる (画面は出さない。進み具合はこのウィザードに出す) }
procedure RunVelopackSetup();
var
  ResultCode: Integer;
  LogFile: String;
begin
  WizardForm.StatusLabel.Caption := CustomMessage('Installing');
  WizardForm.ProgressGauge.Style := npbstMarquee;
  LogFile := ExpandConstant('{%TEMP}\Edamichi-Setup.log');
  if not Exec(ExpandConstant('{tmp}\EdamichiVelopackSetup.exe'),
              '--silent --installto "' + RemoveBackslashUnlessRoot(WizardDirValue()) + '" --log "' + LogFile + '"',
              '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
  begin
    WizardForm.ProgressGauge.Style := npbstNormal;
    RaiseException(FmtMessage(CustomMessage('SetupFailed'), [IntToStr(ResultCode), LogFile]));
  end;
  WizardForm.ProgressGauge.Style := npbstNormal;
end;
