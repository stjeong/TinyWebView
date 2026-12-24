# TinyWebView

`TinyWebView`는 브라우저 엔진 없이 HTML을 직접 해석해 그리는 읽기용 뷰어입니다. WebView2처럼 **별도 프로세스**(`TinyWebView.exe`)로 실행되고, 그 창이 호스트 프로그램의 창 안에 자식 창으로 들어갑니다. BlogReader에 묶여 있지 않으므로 다른 프로그램에서도 쓸 수 있습니다.

지원하는 것:

- 제목, 문단, 목록, 인용, 코드 블록(가로 스크롤), 표(colspan / rowspan, 넓은 표는 표 안에서 가로 스크롤), 그림(PNG / JPEG / GIF / WebP 등, 비동기 내려받기), 링크와 `#위치` 이동
- `style` 속성의 CSS 일부: 글자 색 / 크기 / 굵기 / 기울임, 배경, 정렬, 줄 간격, `white-space`, `margin` / `padding` / `border`, `width` / `height`, `display`, `float` / `clear` 등
- 텍스트 선택과 복사, 찾기, 확대·축소, 라이트 / 다크 테마(글에 지정된 색은 다크 테마에 맞게 조정)

지원하지 않는 것: 스크립트, `<style>` / 외부 스타일시트, iframe / 동영상 / 오디오 임베드, SVG, 수식(MathML / TeX), 입력 양식. 이런 내용은 자리 표시 문구(가능하면 원본 링크 포함)로 바꿔 보여 주고, 무엇이 빠졌는지 호스트에 알립니다.

## 다른 프로그램에서 쓰기

1. `Client/TinyWebViewHost.cs`와 `Client/TinyWebViewProtocol.cs` 두 파일을 프로젝트에 넣습니다(WinForms). `TinyWebView.csproj`를 `ProjectReference`로 걸면 `TinyWebView.exe`가 출력 폴더에 함께 복사됩니다. 그렇게 하지 않으면 `TinyWebView.exe`, `TinyWebView.dll`, `TinyWebView.deps.json`, `TinyWebView.runtimeconfig.json`을 프로그램 옆에 둡니다.
2. `TinyWebViewHost` 컨트롤을 폼에 올립니다. 컨트롤의 창이 만들어진 뒤 `SetHtml`을 처음 부를 때 뷰어 프로세스가 시작됩니다.

```csharp
var view = new TinyWebViewHost { Dock = DockStyle.Fill };
view.LinkClicked += url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
view.Reported += codes => { /* "iframe", "math", "empty" 등: 표시하지 못한 내용 */ };
Controls.Add(view);

view.SetTheme(dark: false, Color.White, Color.Black);
view.SetHtml("<h1>제목</h1><p>본문</p>", baseUrl: "https://example.com/post/1");
// 폼을 닫을 때: view.Stop();
```

WinForms가 아닌 프로그램은 `TinyWebViewProtocol.cs`의 규약만 따르면 됩니다.

- 실행: `TinyWebView.exe --parent 0x<호스트 창 핸들>`. 뷰어는 그 창의 자식 창을 만들고, 등록 메시지 `TinyWebView.ChildReady`(wParam = 뷰어 창 핸들)를 호스트 창에 보냅니다. 크기는 호스트가 `MoveWindow`로 맞춥니다.
- 호스트 → 뷰어 (`WM_COPYDATA`, UTF-16 문자열): `1` 문서 표시(기준 URL, 줄 바꿈, HTML), `2` 테마(`dark|light;#배경;#글자`), `3` 명령(`copy`, `selectall`, `find`, `top`, `zoom:1.25`)
- 뷰어 → 호스트 (`WM_COPYDATA`): `101` 링크 클릭(URL), `102` 마우스 아래 링크 주소, `103` 표시하지 못한 내용의 코드 목록
- HTML에서 호스트가 덧붙인 부분(머리글 등)에 `data-chrome` 속성을 주면 본문이 비었는지 판단할 때 제외됩니다.
- 뷰어가 처리하지 않는 키(`F11`, `Esc` 등)는 호스트 창으로 다시 보내므로 호스트의 단축키가 그대로 동작합니다.
- 종료: 호스트가 뷰어 창에 `WM_CLOSE`를 보냅니다. 호스트 창이 없어지면 뷰어는 스스로 끝납니다.

`TinyWebView.exe [파일.html]`처럼 `--parent` 없이 실행하면 독립 창으로 열려서 파일을 바로 볼 수 있습니다.

## 빌드

필요한 것: .NET 11 SDK.

```powershell
dotnet build -c Release
.\bin\Release\net8.0-windows\TinyWebView.exe 문서.html
```

단일 파일로 배포: `dotnet publish -c Release -f <대상>` → `bin\Release\<대상>\win-x64\publish\TinyWebView.exe` 하나(대상: `net8.0-windows` ~ `net11.0-windows`, 그 버전 이상의 .NET 데스크톱 런타임 필요).

호스트 컨트롤 DLL: `dotnet publish Client\TinyWebViewHost.csproj -c Release -f <대상>` → `Client\bin\Release\<대상>\publish\TinyWebViewHost.dll` 하나(대상: `net8.0-windows` ~ `net11.0-windows`). 두 소스 파일을 넣는 대신 이 DLL을 참조해도 됩니다.

## 소스 구성

| 파일 | 역할 |
| --- | --- |
| `Client/` | 호스트 쪽 코드: `TinyWebViewHost` 컨트롤, 프로세스 간 규약(`TinyWebViewProtocol`) |
| `HtmlParser.cs`, `Style.cs` | HTML 파서, 태그 기본 스타일과 `style` 속성 해석, 테마 색 |
| `Boxes.cs`, `Layout.cs` | 박스 트리 만들기, 블록 / 인라인 / float / 표 배치 |
| `HtmlPanel.cs`, `HtmlPanel.Interaction.cs` | 그리기, 스크롤, 선택, 찾기, 호스트와의 메시지 |
| `Gdi.cs`, `ImageStore.cs`, `Program.cs` | GDI 글자 출력, 그림 내려받기와 디코딩, 진입점(임베드 / 독립 창) |
