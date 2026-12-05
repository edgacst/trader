; EdgarCaster Live 설치 프로그램 스크립트 (Inno Setup)
;
; 이 스크립트는 "dotnet publish"로 만든 자체 포함(self-contained) 배포본을
; 다른 사람 PC에서도 .NET 설치 여부와 무관하게 바로 실행되는 설치 프로그램(.exe)으로
; 패키징합니다.
;
; 먼저 아래 명령으로 publish 결과물을 만들어야 합니다 (README의 publish 안내 참고):
;   dotnet publish .\StockCasterLive\StockCasterLive\StockCasterLive.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
;
; 그 다음 이 .iss 파일을 Inno Setup Compiler로 열어 Build > Compile (또는 F9) 하면
; Output 폴더(기본값: 이 파일과 같은 위치의 "Output")에 설치 프로그램 exe가 생성됩니다.
;
; 프로젝트 폴더/네임스페이스 이름(StockCasterLive)은 내부 코드일 뿐이라 그대로 두고,
; 사용자에게 보이는 이름(AppName)과 실행파일 이름(exe, csproj의 AssemblyName)만
; EdgarCaster Live/EdgarCasterLive.exe로 바꿨다 — MyPublishDir/MyIconFile 안의
; "StockCasterLive\" 폴더 경로는 그대로다(폴더 이름은 안 바꿨으므로).

#define MyAppName "EdgarCaster Live"
#define MyAppVersion "0.2.0"
#define MyAppPublisher "에드가씨에스트"
#define MyAppExeName "EdgarCasterLive.exe"
#define MyPublishDir "StockCasterLive\bin\Release\net8.0-windows\win-x64\publish"
#define MyIconFile "StockCasterLive\icon.ico"

[Setup]
AppId={{B5B6B0D1-5C8E-4E9A-9B5E-9A2C9C6B6E31}}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=EdgarCasterLive-Setup-{#MyAppVersion}
Compression=lzma
SolidCompression=yes
SetupIconFile={#MyIconFile}
UninstallDisplayIcon={app}\{#MyAppExeName}
ArchitecturesInstallIn64BitMode=x64
WizardStyle=modern

[Tasks]
Name: "desktopicon"; Description: "바탕화면에 아이콘 만들기"; GroupDescription: "추가 아이콘:"; Flags: checkedonce

[Files]
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{#MyAppName} 제거"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{#MyAppName} 실행"; Flags: nowait postinstall skipifsilent
