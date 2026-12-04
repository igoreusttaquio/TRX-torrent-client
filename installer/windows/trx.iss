; Instalador do TRX Torrent para Windows (Inno Setup 6).
; A CI compila com:
;   iscc /DAppVersion=1.2.3 /DSourceDir=<pasta do dotnet publish> /DOutputDir=<saída> installer\windows\trx.iss
;
; Sem anúncios, sem programas embutidos, sem ofertas: só o TRX.
; Instala por usuário (sem pedir administrador), o que deixa a atualização automática
; rodar em silêncio, sem UAC.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
; O Windows só aceita números na versão do arquivo: "1.2.3-beta.1" vira "1.2.3".
#define NumericVersion Copy(AppVersion, 1, Pos("-", AppVersion + "-") - 1)
#ifndef SourceDir
  #define SourceDir "..\..\publish\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\dist"
#endif
#ifndef Repository
  #define Repository "igoreusttaquio/TRX-torrent-client"
#endif

#define AppName "TRX Torrent"
#define AppExe "TRX.exe"
#define ProgId "TRXTorrent.torrent"
#define RunningMutex "TRX-Torrent-Running"

[Setup]
; Nunca trocar o AppId: é ele que faz a versão nova substituir a velha.
AppId={{6F1B2C7E-4D8A-4E3B-9C51-2A7F0D9E8B14}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=TRX Torrent
AppPublisherURL=https://github.com/{#Repository}
AppSupportURL=https://github.com/{#Repository}/issues
AppUpdatesURL=https://github.com/{#Repository}/releases
VersionInfoVersion={#NumericVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription=Instalador do {#AppName}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=TRX-Torrent-Setup-x64
SetupIconFile=..\..\src\TRX.App\Assets\trx.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
WizardImageFile=wizard.bmp,wizard-150.bmp,wizard-200.bmp
WizardSmallImageFile=wizard-small.bmp,wizard-small-150.bmp,wizard-small-200.bmp
Compression=lzma2/ultra64
SolidCompression=yes
LZMANumBlockThreads=4
; "Close for update": o Restart Manager pede para o TRX fechar (ele grava a lista e sai)
; e, numa instalação à mão, abre de novo no fim.
CloseApplications=yes
RestartApplications=yes
ChangesAssociations=yes
SetupMutex=TRX-Torrent-Setup

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ptbr.AssocTorrent=Abrir arquivos .torrent com o TRX
ptbr.AssocMagnet=Abrir links magnet com o TRX
ptbr.Associations=Associações:
ptbr.WaitingClose=Esperando o TRX Torrent fechar...
en.AssocTorrent=Open .torrent files with TRX
en.AssocMagnet=Open magnet links with TRX
en.Associations=Associations:
en.WaitingClose=Waiting for TRX Torrent to close...

[Tasks]
Name: "assoctorrent"; Description: "{cm:AssocTorrent}"; GroupDescription: "{cm:Associations}"
Name: "assocmagnet"; Description: "{cm:AssocMagnet}"; GroupDescription: "{cm:Associations}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; Uma versão nova não deve herdar arquivos que a velha tinha e ela não tem mais.
Type: filesandordirs; Name: "{app}\libvlc"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; .torrent → TRX (HKA = HKCU numa instalação por usuário, HKLM se instalado para todos).
Root: HKA; Subkey: "Software\Classes\.torrent\OpenWithProgids"; ValueType: string; ValueName: "{#ProgId}"; ValueData: ""; Flags: uninsdeletevalue; Tasks: assoctorrent
Root: HKA; Subkey: "Software\Classes\.torrent"; ValueType: string; ValueName: ""; ValueData: "{#ProgId}"; Flags: uninsdeletevalue; Tasks: assoctorrent
Root: HKA; Subkey: "Software\Classes\.torrent"; ValueType: string; ValueName: "Content Type"; ValueData: "application/x-bittorrent"; Tasks: assoctorrent
Root: HKA; Subkey: "Software\Classes\{#ProgId}"; ValueType: string; ValueName: ""; ValueData: "Arquivo torrent"; Flags: uninsdeletekey; Tasks: assoctorrent
Root: HKA; Subkey: "Software\Classes\{#ProgId}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe},0"; Tasks: assoctorrent
Root: HKA; Subkey: "Software\Classes\{#ProgId}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: assoctorrent
; magnet: → TRX
Root: HKA; Subkey: "Software\Classes\magnet"; ValueType: string; ValueName: ""; ValueData: "URL:Link magnet"; Flags: uninsdeletekey; Tasks: assocmagnet
Root: HKA; Subkey: "Software\Classes\magnet"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""; Tasks: assocmagnet
Root: HKA; Subkey: "Software\Classes\magnet\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#AppExe},0"; Tasks: assocmagnet
Root: HKA; Subkey: "Software\Classes\magnet\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: assocmagnet
; Aparece em "Abrir com" e em Aplicativos padrão.
Root: HKA; Subkey: "Software\Classes\Applications\{#AppExe}\SupportedTypes"; ValueType: string; ValueName: ".torrent"; ValueData: ""; Flags: uninsdeletekey

[Run]
; Instalação à mão: caixa "Abrir o TRX Torrent" no fim.
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; Atualização pelo app (/SILENT /RELAUNCH=1): abre o TRX de novo sozinho.
Filename: "{app}\{#AppExe}"; Flags: nowait runasoriginaluser; Check: IsRelaunch

[UninstallDelete]
Type: filesandordirs; Name: "{app}\libvlc"

[Code]
function IsRelaunch: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:RELAUNCH|0}') = '1');
end;

{ O app chama o instalador no fim do fechamento; espera ele terminar de gravar e sair. }
function InitializeSetup: Boolean;
var
  Waited: Integer;
begin
  Result := True;
  Waited := 0;
  while CheckForMutexes('{#RunningMutex}') and (Waited < 30000) do
  begin
    if Waited = 0 then
      Log(CustomMessage('WaitingClose'));
    Sleep(250);
    Waited := Waited + 250;
  end;
end;
