#define MyAppName      "Aurora Player"
#define MyAppVersion   "1.6.1.0"
#define MyAppPublisher "Виталий Николаевич (vitalikkontr)"
#define MyAppExeName   "AuroraPlayer.exe"
#define MyAppURL       "https://github.com/vitalikkontr"

; Папка со сборкой (Release → Publish)
#define MySourceDir    "C:\Users\vital\source\repos\Aurora Player"
#define MyPublishDir   MySourceDir + "\bin\Release\net8.0-windows7.0\win-x64\publish"

[Setup]
; GUID не менять: по нему установщик понимает, что это обновление уже установленной версии
AppId={{A1B2C3D4-E5F6-7890-ABCD-EF1234567890}}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
AppCopyright=© 2027 Виталий Николаевич (vitalikkontr)
VersionInfoVersion={#MyAppVersion}
VersionInfoProductName={#MyAppName}

; Путь к лицензии
LicenseFile=Assets\LICENSE.rtf

DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes

OutputDir=Output
OutputBaseFilename=AuroraPlayerSetup_{#MyAppVersion}
SetupIconFile={#MySourceDir}\app.ico

Compression=lzma2
SolidCompression=yes
WizardStyle=modern

UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}

PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

ChangesAssociations=yes
LanguageDetectionMethod=uilanguage
CreateAppDir=yes
AlwaysShowComponentsList=no

; Если плеер запущен (в том числе спрятан в трее) — Windows предложит его закрыть перед заменой файлов
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Дополнительные задачи:"
Name: "contextmenu_files"; Description: "Открывать музыкальные файлы через Aurora Player"; GroupDescription: "Интеграция с проводником:"; Flags: checkedonce
Name: "contextmenu_folder"; Description: "Открывать папки через Aurora Player"; GroupDescription: "Интеграция с проводником:"; Flags: checkedonce

[Files]
Source: "{#MySourceDir}\app.ico"; DestDir: "{app}"; Flags: ignoreversion
; Весь вывод publish (AuroraPlayer.exe, библиотеки, ffmpeg.exe и т.д.)
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
; Из меню «Пуск» и с рабочего стола значок можно закрепить на панели задач (правый клик → «Закрепить на панели задач»)
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Удалить Aurora Player"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; ── Тип файла «Аудиофайл Aurora Player» ──
Root: HKLM; Subkey: "Software\Classes\AuroraPlayer.AudioFile"; ValueType: string; ValueName: ""; ValueData: "Аудиофайл Aurora Player"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\AuroraPlayer.AudioFile\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"
Root: HKLM; Subkey: "Software\Classes\AuroraPlayer.AudioFile\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""

; ── Расширения, которые умеет воспроизводить плеер (пункт «Открыть с помощью») ──
Root: HKLM; Subkey: "Software\Classes\.mp3\OpenWithProgids";  ValueType: string; ValueName: "AuroraPlayer.AudioFile"; ValueData: ""; Tasks: contextmenu_files; Flags: uninsdeletevalue
Root: HKLM; Subkey: "Software\Classes\.flac\OpenWithProgids"; ValueType: string; ValueName: "AuroraPlayer.AudioFile"; ValueData: ""; Tasks: contextmenu_files; Flags: uninsdeletevalue
Root: HKLM; Subkey: "Software\Classes\.wav\OpenWithProgids";  ValueType: string; ValueName: "AuroraPlayer.AudioFile"; ValueData: ""; Tasks: contextmenu_files; Flags: uninsdeletevalue
Root: HKLM; Subkey: "Software\Classes\.ogg\OpenWithProgids";  ValueType: string; ValueName: "AuroraPlayer.AudioFile"; ValueData: ""; Tasks: contextmenu_files; Flags: uninsdeletevalue
Root: HKLM; Subkey: "Software\Classes\.opus\OpenWithProgids"; ValueType: string; ValueName: "AuroraPlayer.AudioFile"; ValueData: ""; Tasks: contextmenu_files; Flags: uninsdeletevalue
Root: HKLM; Subkey: "Software\Classes\.m4a\OpenWithProgids";  ValueType: string; ValueName: "AuroraPlayer.AudioFile"; ValueData: ""; Tasks: contextmenu_files; Flags: uninsdeletevalue
Root: HKLM; Subkey: "Software\Classes\.aac\OpenWithProgids";  ValueType: string; ValueName: "AuroraPlayer.AudioFile"; ValueData: ""; Tasks: contextmenu_files; Flags: uninsdeletevalue
Root: HKLM; Subkey: "Software\Classes\.wma\OpenWithProgids";  ValueType: string; ValueName: "AuroraPlayer.AudioFile"; ValueData: ""; Tasks: contextmenu_files; Flags: uninsdeletevalue
Root: HKLM; Subkey: "Software\Classes\.ape\OpenWithProgids";  ValueType: string; ValueName: "AuroraPlayer.AudioFile"; ValueData: ""; Tasks: contextmenu_files; Flags: uninsdeletevalue
Root: HKLM; Subkey: "Software\Classes\.mp4\OpenWithProgids";  ValueType: string; ValueName: "AuroraPlayer.AudioFile"; ValueData: ""; Tasks: contextmenu_files; Flags: uninsdeletevalue
Root: HKLM; Subkey: "Software\Classes\.wv\OpenWithProgids";   ValueType: string; ValueName: "AuroraPlayer.AudioFile"; ValueData: ""; Tasks: contextmenu_files; Flags: uninsdeletevalue
Root: HKLM; Subkey: "Software\Classes\.aiff\OpenWithProgids"; ValueType: string; ValueName: "AuroraPlayer.AudioFile"; ValueData: ""; Tasks: contextmenu_files; Flags: uninsdeletevalue
Root: HKLM; Subkey: "Software\Classes\.aif\OpenWithProgids";  ValueType: string; ValueName: "AuroraPlayer.AudioFile"; ValueData: ""; Tasks: contextmenu_files; Flags: uninsdeletevalue
Root: HKLM; Subkey: "Software\Classes\.m4b\OpenWithProgids";  ValueType: string; ValueName: "AuroraPlayer.AudioFile"; ValueData: ""; Tasks: contextmenu_files; Flags: uninsdeletevalue

; ── Контекстное меню папок ──
; Имя ключа AuroraPlayer.Open совпадает с тем, который плеер сам создаёт у пользователя (ShellIntegration),
; поэтому в меню Проводника будет ОДИН пункт, а не два.
Root: HKLM; Subkey: "Software\Classes\Directory\shell\AuroraPlayer.Open"; ValueType: string; ValueName: ""; ValueData: "Открыть в Aurora Player"; Tasks: contextmenu_folder; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\Directory\shell\AuroraPlayer.Open"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\{#MyAppExeName},0"; Tasks: contextmenu_folder
Root: HKLM; Subkey: "Software\Classes\Directory\shell\AuroraPlayer.Open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: contextmenu_folder

[Run]
; Запуск от имени обычного пользователя (не администратора): иначе Проводник не сможет передать плееру папки/файлы
Filename: "{app}\{#MyAppExeName}"; Description: "Запустить {#MyAppName}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
; Плеер сам добавляет пункт меню папок в профиль пользователя — при удалении программы убираем и его
Filename: "{app}\{#MyAppExeName}"; Parameters: "--unregister-shell"; Flags: runhidden skipifdoesntexist; RunOnceId: "UnregisterShellMenu"

[Code]
// Обновление иконок/ассоциаций в Проводнике
procedure SHChangeNotify(wEventId: Longint; uFlags: UINT; dwItem1, dwItem2: Integer);
  external 'SHChangeNotify@shell32.dll stdcall';

const
  SHCNE_ASSOCCHANGED = $08000000;
  SHCNF_IDLIST = 0;

// Закрывает запущенный плеер (в том числе спрятанный в трее): сначала мягко (плеер успевает сохранить
// настройки и плейлист), и только если не закрылся — принудительно.
procedure CloseRunningPlayer();
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(1500);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseRunningPlayer();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  CloseRunningPlayer();
  Result := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, 0, 0);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, 0, 0);
end;