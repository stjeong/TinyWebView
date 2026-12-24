# TinyWebView

<img src="src/TinyWebView.ico" width="64" align="right" alt="">

**TinyWebView**(`TinyWebView.exe`)는 브라우저 엔진 없이 HTML을 직접 해석하고 그리는 작고 가벼운 **읽기 전용 HTML 뷰어**입니다.
WebView2나 CEF처럼 큰 런타임을 설치하지 않아도 되고, .NET과 GDI만으로 동작합니다.

블로그 글, 도움말, 메일 본문처럼 "읽기만 하면 되는" HTML을 프로그램 안에 보여 주는 용도로 만들었습니다.

- **독립 실행**: `TinyWebView.exe 문서.html`로 실행하거나, 창에 HTML 파일을 끌어다 놓아 바로 볼 수 있습니다.
- **다른 프로그램에 넣기**: WebView2처럼 **별도 프로세스**로 실행되어 호스트 프로그램의 창 안에 자식 창으로 들어갑니다. 뷰어가 멈추거나 죽어도 호스트는 영향을 받지 않고, 뷰어는 자동으로 다시 시작됩니다.

## 내려받기와 설치

[Releases](../../releases)에서 내려받습니다. 실행하려면 [.NET 데스크톱 런타임](https://dotnet.microsoft.com/download/dotnet) 8 이상(8, 9, 10, 11 중 아무거나)이 필요합니다.

| 파일 | 내용 |
| --- | --- |
| `TinyWebView-<버전>-win-x64.zip` | `net8.0-windows` / `net9.0-windows` / `net10.0-windows` / `net11.0-windows` 폴더마다 `TinyWebView.exe`(단일 파일)와 `TinyWebViewHost.dll`, 그리고 `README.md`, `LICENSE`. 설치된 .NET 버전의 폴더를 골라 바로 실행합니다(모르면 `net8.0-windows`). |
| `TinyWebView-<버전>-x64.msix` | 설치 패키지(.NET 8용 뷰어, 8 이상 어느 런타임에서나 실행). 시작 메뉴에 등록되고, `.html` / `.htm`의 "연결 프로그램"에 나옵니다. |
| `TinyWebView-<버전>.cer` | MSIX에 서명한 자체 서명 인증서 |

MSIX가 자체 서명 인증서로 서명된 경우, 설치 전에 관리자 PowerShell에서 인증서를 한 번 신뢰하도록 등록합니다.

```powershell
Import-Certificate -FilePath .\TinyWebView-<버전>.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
```

## 주요 기능

### 표시

- 제목, 문단, 목록, 인용, 가로선, 코드 블록(긴 줄은 블록 안에서 가로 스크롤)
- 표: `colspan` / `rowspan`, 넓은 표는 표 안에서 가로 스크롤
- 그림: PNG / JPEG / GIF / WebP 등. 웹 그림은 비동기로 내려받으므로 문서가 먼저 표시됩니다.
- 링크 클릭과 문서 안 `#위치` 이동
- `style` 속성의 CSS 일부
  - 글자: 색, 크기, 굵기, 기울임, 줄 간격, `white-space`
  - 상자: 배경, `margin` / `padding` / `border`, `width` / `height`, `display`
  - 배치: 정렬, `float` / `clear`

### 읽기 편의

- 텍스트 선택과 복사, 모두 선택
- 찾기(오른쪽 위 찾기 상자, 다음 / 이전 찾기)
- 확대·축소
- 라이트 / 다크 테마. 다크 테마에서는 글에 지정된 색도 읽기 좋게 조정합니다.
- PerMonitorV2 DPI 지원: 배율이 다른 모니터로 옮겨도 선명하게 다시 그립니다.

### 지원하지 않는 것

스크립트, `<style>` / 외부 스타일시트, iframe / 동영상 / 오디오 임베드, SVG, 수식(MathML / TeX), 입력 양식.
이런 내용은 빈칸으로 두지 않고 자리 표시 문구(가능하면 원본 링크 포함)로 바꿔 보여 주며, 무엇이 빠졌는지 호스트 프로그램에 알려 줍니다.

## 단축키

| 키 | 동작 |
| --- | --- |
| `↑` / `↓`, 마우스 휠 | 줄 단위 스크롤 |
| `PageUp` / `PageDown`, `Shift+Space` / `Space` | 페이지 단위 스크롤 |
| `Home` / `End` | 문서 처음 / 끝 |
| `Shift` + 마우스 휠 | 넓은 표·코드 블록 가로 스크롤 |
| `Ctrl+A` | 모두 선택 |
| `Ctrl+C`, `Ctrl+Insert` | 복사 |
| `Ctrl+F` | 찾기 |
| `F3` / `Shift+F3` | 다음 / 이전 찾기 |
| `Esc` | 찾기 상자 닫기 |
| `Ctrl` + `+` / `-`, `Ctrl` + 마우스 휠 | 확대 / 축소 |
| `Ctrl+0` | 원래 크기 |

오른쪽 클릭 메뉴에서도 복사, 모두 선택, 찾기를 쓸 수 있습니다.

## 독립 실행

```powershell
TinyWebView.exe 문서.html
```

인수 없이 실행하면 빈 창이 열리고, HTML 파일을 끌어다 놓으면 표시합니다. 창 제목에는 파일 이름과 프로그램 버전이 나옵니다.
환경 변수 `TINYWEBVIEW_DARK=1`을 주면 다크 테마로 열립니다.

## 다른 프로그램에서 쓰기

### WinForms

1. 다음 중 하나를 고릅니다.
   - **NuGet 패키지 (가장 간단)**: `dotnet add package TinyWebView`. `TinyWebViewHost.dll`이 참조되고, 뷰어 `TinyWebView.exe`도 빌드·배포 출력 폴더에 자동으로 복사되므로 2번은 할 필요가 없습니다.
   - **DLL 참조**: `TinyWebViewHost.dll`(`src/Client/TinyWebViewHost.csproj`의 출력, 파일 하나)을 참조하거나 프로젝트를 `ProjectReference`로 겁니다.
   - **소스 포함**: `src/Client/TinyWebViewHost.cs`와 `src/Client/TinyWebViewProtocol.cs`를 프로젝트에 넣습니다.
2. DLL이나 소스를 쓰는 경우, 뷰어 `TinyWebView.exe`는 프로그램 옆에 있어야 합니다. `TinyWebView.csproj`를 `ProjectReference`로 걸면 `TinyWebView.exe`가 출력 폴더에 함께 복사됩니다. 그렇게 하지 않으면 단일 파일로 배포한 `TinyWebView.exe` 하나를 프로그램 옆에 둡니다(아래 "단일 파일로 배포" 참고).
3. `TinyWebViewHost` 컨트롤을 폼에 올립니다. 컨트롤의 창이 만들어진 뒤 `SetHtml`을 처음 부를 때 뷰어 프로세스가 시작됩니다.

```csharp
var view = new TinyWebViewHost { Dock = DockStyle.Fill };
view.LinkClicked += url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
view.Reported += codes => { /* "iframe", "math", "empty" 등: 표시하지 못한 내용 */ };
Controls.Add(view);

view.SetTheme(dark: false, Color.White, Color.Black);
view.SetHtml("<h1>제목</h1><p>본문</p>", baseUrl: "https://example.com/post/1");
// 폼을 닫을 때: view.Stop();
```

### 그 밖의 프로그램 (Win32 메시지 규약)

WinForms가 아닌 프로그램은 `TinyWebViewProtocol.cs`의 규약만 따르면 됩니다.

- **실행**: `TinyWebView.exe --parent 0x<호스트 창 핸들>`. 뷰어는 그 창의 자식 창을 만들고, 등록 메시지 `TinyWebView.ChildReady`(wParam = 뷰어 창 핸들)를 호스트 창에 보냅니다. 크기는 호스트가 `MoveWindow`로 맞춥니다.
- **호스트 → 뷰어** (`WM_COPYDATA`, UTF-16 문자열)

  | 코드 | 내용 |
  | --- | --- |
  | `1` | 문서 표시: 기준 URL, 줄 바꿈, HTML |
  | `2` | 테마: `dark\|light;#배경;#글자` |
  | `3` | 명령: `copy`, `selectall`, `find`, `top`, `zoom:1.25` |

- **뷰어 → 호스트** (`WM_COPYDATA`)

  | 코드 | 내용 |
  | --- | --- |
  | `101` | 링크 클릭(URL) |
  | `102` | 마우스 아래 링크 주소 |
  | `103` | 표시하지 못한 내용의 코드 목록 |

- HTML에서 호스트가 덧붙인 부분(머리글 등)에 `data-chrome` 속성을 주면, 본문이 비었는지 판단할 때 제외됩니다.
- 뷰어가 처리하지 않는 키(`F11`, `Esc` 등)는 호스트 창으로 다시 보내므로 호스트의 단축키가 그대로 동작합니다.
- **종료**: 호스트가 뷰어 창에 `WM_CLOSE`를 보냅니다. 호스트 창이 없어지면 뷰어는 스스로 끝납니다.

## 빌드

필요한 것: Windows, .NET 11 SDK

```powershell
dotnet build TinyWebView.sln -c Release
.\src\bin\Release\net8.0-windows\TinyWebView.exe 문서.html   # net9.0-windows, net10.0-windows, net11.0-windows도 있음
```

### 단일 파일로 배포

```powershell
dotnet publish src\TinyWebView.csproj -c Release -f net8.0-windows
```

뷰어는 `net8.0-windows`, `net9.0-windows`, `net10.0-windows`, `net11.0-windows`용으로 빌드할 수 있고, 각각 `src\bin\Release\<대상>\win-x64\publish\TinyWebView.exe` 파일 하나만 만들어집니다(약 280~370KB). 실행하려면 그 .NET 버전 이상의 데스크톱 런타임이 필요합니다. 같은 버전이 없으면 설치된 더 새 런타임에서 실행됩니다(`RollForward=Major`).

호스트 컨트롤 DLL:

```powershell
dotnet publish src\Client\TinyWebViewHost.csproj -c Release -f net8.0-windows
```

`net8.0-windows`, `net9.0-windows`, `net10.0-windows`, `net11.0-windows`용으로 빌드할 수 있고, 각각 `src\Client\bin\Release\<대상>\publish\TinyWebViewHost.dll` 파일 하나만 만들어집니다(디버그 정보 포함, `deps.json` / `pdb` 없음). `-f` 없이 `dotnet build`를 하면 네 가지를 모두 빌드합니다.

### 릴리스 파일 (zip / msix / nupkg)

```powershell
pwsh packaging\build-release.ps1 -OutDir artifacts
```

`artifacts`에 zip, 서명된 msix, (자체 서명이면) cer, nupkg를 만듭니다. Windows SDK(`makeappx.exe`, `signtool.exe`)가 필요합니다.

NuGet 패키지 `TinyWebView.<버전>.nupkg`도 함께 만듭니다. 패키지에는 .NET 8 / 9 / 10 / 11용 `TinyWebViewHost.dll`(`lib/<대상>/`, 프로그램의 대상에 맞는 것이 자동으로 선택됨), .NET 8 / 9 / 10 / 11용 단일 파일 `TinyWebView.exe`(`viewer/<대상>/`), 그리고 그중 프로그램의 .NET 버전에 맞는 exe(프로그램보다 새 버전은 고르지 않음, .NET 12 프로그램이면 .NET 11용)를 출력 폴더로 복사하는 `build/TinyWebView.targets`가 들어 있습니다.

GitHub Actions(`.github/workflows/release.yml`)는 push와 pull request마다 같은 스크립트로 빌드해 결과를 워크플로 아티팩트로 남깁니다. `src/TinyWebView.csproj`의 `<Version>`과 같은 태그(예: `v1.0.6`)를 push하면 nuget.org에 패키지를 올리고, GitHub 릴리스를 만들어 파일을 올립니다.

```powershell
git tag v1.0.6
git push origin v1.0.6
```

nuget.org 배포는 API 키 없이 [Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing)으로 합니다. 워크플로가 GitHub OIDC 토큰을 nuget.org에서 1시간짜리 임시 키로 바꿔 올립니다. 처음 한 번 다음을 설정합니다.

1. nuget.org에서 사용자 이름 → **Trusted Publishing** → 정책 추가: Repository Owner `stjeong`, Repository `TinyWebView`, Workflow File `release.yml`, Environment는 비워 둡니다.
2. 저장소 시크릿 `NUGET_USER`에 nuget.org 사용자 이름(프로필 이름, 이메일 아님)을 넣습니다.

`NUGET_USER`가 없으면 NuGet 배포는 경고만 남기고 건너뜁니다.

자체 인증서로 서명하려면 저장소 시크릿 `MSIX_CERTIFICATE`(`.pfx`의 base64)와 `MSIX_CERTIFICATE_PASSWORD`를 설정합니다. 없으면 실행할 때마다 자체 서명 인증서(`CN=TinyWebView`)를 만들어 서명합니다.

## 소스 구성

| 파일 | 역할 |
| --- | --- |
| `src/Client/` | 호스트 쪽 코드: `TinyWebViewHost` 컨트롤, 프로세스 간 규약(`TinyWebViewProtocol`). `TinyWebViewHost.csproj`로 DLL을 만듭니다. |
| `src/HtmlParser.cs`, `src/Style.cs` | HTML 파서, 태그 기본 스타일과 `style` 속성 해석, 테마 색 |
| `src/Boxes.cs`, `src/Layout.cs` | 박스 트리 만들기, 블록 / 인라인 / float / 표 배치 |
| `src/HtmlPanel.cs`, `src/HtmlPanel.Interaction.cs` | 그리기, 스크롤, 선택, 찾기, 호스트와의 메시지 |
| `src/Gdi.cs`, `src/ImageStore.cs` | GDI 글자 출력, 그림 내려받기와 디코딩 |
| `src/Program.cs` | 진입점: 임베드 모드 / 독립 창 |
| `src/TinyWebView.ico` | 프로그램 아이콘 (`tools/make-icon.ps1`로 생성) |
| `packaging/` | MSIX 매니페스트와 로고, 릴리스 파일을 만드는 스크립트 |
| `.github/workflows/release.yml` | GitHub Actions 빌드와 릴리스 |

## 라이선스

[MIT 라이선스](LICENSE)를 따릅니다.
