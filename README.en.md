<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/wordmark-dark.svg">
    <img src="docs/assets/wordmark.svg" width="548" alt="AutoCAD AI Assistant">
  </picture>
</p>

<h3 align="center">Turn sketches and instructions into editable CAD geometry</h3>
<p align="center">绘制断面、导入 PDF、核对尺寸与填充。</p>

<p align="center">
  <a href="https://github.com/sunzhejian/autocad-ai-assistant/releases/latest"><img src="docs/assets/icons/download.svg" width="15" height="15" align="absmiddle" alt="">&nbsp;Download</a>&nbsp;&nbsp;
  &nbsp;&nbsp;  <a href="#installation"><img src="docs/assets/icons/book.svg" width="15" height="15" align="absmiddle" alt="">&nbsp;Installation</a>&nbsp;&nbsp;
  &nbsp;&nbsp;  <a href="#try-the-example"><img src="docs/assets/icons/draft.svg" width="15" height="15" align="absmiddle" alt="">&nbsp;Examples</a>&nbsp;&nbsp;
  &nbsp;&nbsp;  <a href="#commands"><img src="docs/assets/icons/terminal.svg" width="15" height="15" align="absmiddle" alt="">&nbsp;Commands</a>&nbsp;&nbsp;
  &nbsp;&nbsp;  <a href="CHANGELOG.md"><img src="docs/assets/icons/changes.svg" width="15" height="15" align="absmiddle" alt="">&nbsp;Changelog</a>&nbsp;&nbsp;
  &nbsp;&nbsp;  <a href="https://github.com/sunzhejian/autocad-ai-assistant/issues/new/choose"><img src="docs/assets/icons/chat.svg" width="15" height="15" align="absmiddle" alt="">&nbsp;Issues</a>
</p>

<p align="center">
  <a href="https://github.com/sunzhejian/autocad-ai-assistant/releases/latest"><img src="https://img.shields.io/github/v/release/sunzhejian/autocad-ai-assistant?label=Release&amp;logo=github&amp;logoColor=white&amp;color=1467dd" alt="Latest release" height="20"></a>
  <a href="docs/precision-1.6.15.md"><img src="docs/assets/badges/source.svg" alt="Source 1.6.15" height="20"></a>
  <a href="https://github.com/sunzhejian/autocad-ai-assistant/actions/workflows/regression.yml"><img src="https://img.shields.io/github/actions/workflow/status/sunzhejian/autocad-ai-assistant/regression.yml?branch=main&amp;label=CI&amp;logo=githubactions&amp;logoColor=white" alt="GitHub Actions" height="20"></a>
  <a href="#installation"><img src="docs/assets/badges/autocad.svg" alt="AutoCAD 2024" height="20"></a>
  <a href="#installation"><img src="docs/assets/badges/windows.svg" alt="Windows x64" height="20"></a>
  <a href="#build-and-test"><img src="docs/assets/badges/dotnet.svg" alt="C# · .NET Framework 4.8" height="20"></a>
</p>

<p align="center">
  <a href="README.md"><img src="docs/assets/icons/globe.svg" width="16" height="16" align="absmiddle" alt="切换到简体中文"></a>
  <a href="README.md" lang="zh-CN">简体中文</a> &nbsp;·&nbsp; <strong>English</strong>
</p>

**AutoCAD AI Assistant** is an AutoCAD 2024 plug-in for civil and hydraulic drafting. Start with a description or a sketch. The plug-in checks units and geometry before drawing, then reads back dimension values and hatch areas. Edit the resulting AutoCAD entities individually or press `U` once to undo the batch.

## Try the example

Draw a 600 × 300 cm twin box culvert with two 240 × 220 cm openings. No API key required.

<a href="examples/twin-box-culvert.json">
  <picture>
    <source media="(max-width: 640px)" srcset="docs/assets/culvert-compact.svg">
    <img src="docs/assets/culvert.svg" width="920" alt="Twin box culvert in centimeters. Three polylines, one hatch with two openings and four dimensions.">
  </picture>
</a>

1. [Install the plug-in](#installation), open the [sample plan](examples/twin-box-culvert.json) and click **Download raw file** to save the JSON.
2. Start a blank millimeter drawing in AutoCAD. Enter `AIPLAN`, paste the full path to the JSON file and press Enter.
3. Use `DIST` to measure the outside width. It should be **6,000 mm** in model space, with **600** displayed in the source unit of centimeters. Select the hatch to see both openings in one object.

> The diagram illustrates the sample geometry. The plan uses demonstration dimensions and has been tested with both the v1.6.4 release and the v1.6.15 source build.

<details>
<summary>Try the same drawing with a text prompt</summary>

Configure a model, enter `AI` and send the prompt below. Compare the dimensions with the sample plan.

> Draw a twin box culvert cross section in centimeters. Make it 600 wide and 300 high. Use a thickness of 40 for both slabs, the two outer walls and the center wall. Make the two openings equal in width. Dimension the overall width and height, the clear width of the left opening and the clear height of the right opening. Hatch the concrete at 45° and leave both openings empty.

</details>

## Installation

Use **Windows x64, AutoCAD 2024 and .NET Framework 4.8**. The plug-in interface is in Chinese.

1. Download the `win64.zip` archive and its matching `.sha256` file from [GitHub Releases](https://github.com/sunzhejian/autocad-ai-assistant/releases/latest).
2. Run `Get-FileHash -Algorithm SHA256 'path-to-archive.zip'` in PowerShell. Compare the hash with the checksum file, extract the entire archive and run `Install.cmd`.
3. Save your work and restart AutoCAD. Open the **AI 制图** ribbon tab or enter `AI` at the command line.

**Which version do I need?** The latest packaged release is [v1.6.4](https://github.com/sunzhejian/autocad-ai-assistant/releases/tag/v1.6.4). For survey CSV import, automatic dimension text placement and hatch boundary checks, [build the v1.6.15 source](#build-and-test) from `main`.

## Choose a workflow

| Input | How to start | Requirements |
| --- | --- | --- |
| Text or sketch | Enter `AI` and describe the geometry and dimensions. Paste a screenshot or select one view. | An OpenAI Chat Completions-compatible service. Images require a vision model. |
| Vector PDF | Select **图/PDF**, choose a page, clear the prompt and use native import. | Local Python and [PyMuPDF](requirements-pdf.txt). No model required. |
| Scanned PDF or detail | Select the page or crop a view for reconstruction. Include the units, scale and relevant legend. | PDF dependencies and a vision model |
| Local JSON | Enter `AIPLAN` and paste the path to a plan. | No model or Python required |
| Canal survey CSV | Enter `AICANALSECTION`. Specify the water level in meters or press Enter to draw the profile alone. | v1.6.12 or later and the Python 3 standard library |

For PDFs, run `python -m pip install -r requirements-pdf.txt` from the repository root or install `PyMuPDF==1.27.2` separately. Set `CADAI_PYTHON` to the full path to `python.exe` if you have multiple interpreters.

**Before sending a drawing**, make sure you can share it with the configured model provider. Windows DPAPI encrypts the API key under your user account. Native vector PDF import, local plans and survey conversion run locally.

## Commands

| Command | Purpose |
| --- | --- |
| `AI` | Open the assistant, configure the endpoint, model and key, and send drafting requests |
| `AIPLAN` | Run a saved drawing plan |
| `AICANALSECTION` | Draw a survey profile and optional waterline segments from [CSV data](docs/canal-section-plan.md) |
| `AIPERF` / `AIPERFRESTORE` | Reduce live previews or restore the previous display settings |
| `AIUI` / `AIUIOFF` | Restore the drafting interface and enable startup setup, or disable setup at the next launch |
| `AIUIRESTORE` | Restore six backed-up startup preferences and disable automatic setup |

## Check the result

- **Scale and units.** Native PDF import preserves the page layout. Check a known dimension in each view of a multi-scale sheet. In reconstructed views, review orange dimensions marked **（估）** first. They are estimates.
- **Dimensions and hatches.** The current source build checks dimension definition points, hatch loops and openings. Automatic placement respects explicitly positioned text. See the [line clearance example](tests/fixtures/dimension-line-clearance.json) and [validation notes](docs/precision-1.6.15.md).
- **Execution receipts.** Find JSON receipts in `%LOCALAPPDATA%\AutoCAD.AI.Assistant\receipts`. They compare the generated entities with the plan. Check small labels, breaks and alignment across views against the original drawing.

## Build and test

Use Visual Studio MSBuild with the .NET Framework 4.8 Developer Pack and a local AutoCAD 2024 installation. Set `AutoCAD2024Path` to the directory containing the AutoCAD managed assemblies.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test.ps1
MSBuild.exe AutoCAD.AI.Assistant.csproj /p:Configuration=Release /p:Platform=x64 /p:AutoCAD2024Path="C:\Program Files\Autodesk\AutoCAD 2024"
.\Install.ps1
```

Restart AutoCAD to load the new build. The regression tests in the first command run without a CAD installation. Native integration tests use a separate CoreConsole profile.

**Further reading in Chinese** · [Installation](docs/INSTALL.md) · [User guide](docs/guide.md) · [Drawing commands](docs/drawing-capabilities.md) · [Contributing](CONTRIBUTING.md) · [Roadmap](docs/ROADMAP.md) · [Changelog](CHANGELOG.md)

[Report a bug or request a feature](https://github.com/sunzhejian/autocad-ai-assistant/issues/new/choose) with the version, steps and a small example you can share. Keep API keys, `models.json` and confidential drawings out of public issues.
