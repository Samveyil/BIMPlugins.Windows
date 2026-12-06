# BIMPlugins.Windows

[![Revit 2019+](https://img.shields.io/badge/Revit-2019%2B-blue.svg)](https://github.com/Samveyil/BIMPlugins.Windows)
[![Visual Studio 2022](https://img.shields.io/badge/Visual%20Studio-2022-blue)](https://github.com/Samveyil/BIMPlugins.Windows)
[![Nuke](https://img.shields.io/badge/Nuke-Build-blue)](https://nuke.build/)
[![License MIT](https://img.shields.io/badge/License-MIT-blue.svg)](https://github.com/Samveyil/BIMPlugins.Windows/blob/master/LICENSE.txt)
[![NuGet](https://img.shields.io/nuget/v/BIMPlugins.Windows.svg)](https://www.nuget.org/packages/BIMPlugins.Windows)

WPF windows, converters and behaviors for Revit add-ins. Styles come from
[BIMPlugins.MaterialDesign](https://github.com/Samveyil/BIMPlugins.MaterialDesign).

## Installation

```xml
<PackageReference Include="BIMPlugins.Windows" Version="*" />
```

Targets `net48` (Revit 2019–2024) and `net8.0-windows` (Revit 2025). The Revit API is not included.

Revit loads one copy of the assembly per process, so use the same version in all add-ins.

## MessageDialog

```C#
using BIMPlugins.Windows;

MessageDialog.Show("Sheets copied.");

if (MessageDialog.Show("Detach the model?", "Detach", MessageButtons.YesNo, MessageIcon.Question) == MessageResult.Yes)
{
    // ...
}

// No is pressed by Enter.
MessageDialog.Show("Delete 12 views?", buttons: MessageButtons.YesNo, defaultResult: MessageResult.No);
```

Buttons: `Close` (unless set), `Ok`, `OkCancel`, `YesNo`, `YesNoCancel`, `RetryCancel`. Enter presses the default button, the first one unless `defaultResult` names another; Esc and the window's close button answer as Cancel, No or Close. Ctrl+C copies the message.

## ReportDialog

```C#
ReportDialog.Show(closedModels, "Closing models");
```

Long lines wrap. The button or Ctrl+C copies every line; Enter and Esc close it.

## Revit Server

Reads the server structure from `%AppData%\BIMPlugins\RevitServer.xml`. Returns `null` on cancel.
The refresh button of the windows reads the structure again from the servers, with a progress bar and a cancel button;
a window for one version reads that version alone. "Refresh from the server" in the menu of a version, server, project
or folder of the tree reads that one alone. With no file yet, the window says so and offers the refresh.

```C#
using BIMPlugins.Windows.RevitServer;

RSN.StructureFilePath = @"\\server\share\RevitServer.xml"; // optional, another file

IReadOnlyList<RevitServerFile> files = RSN.SelectFiles();   // all versions
IReadOnlyList<RevitServerFile> files23 = RSN.SelectFiles("2023");
RevitServerFile file = RSN.SelectFile("2023");

// file.Name    OLP_R23_NVD11_BASE.rvt
// file.Path    RSN://srv4/Новая дорога 11/00_КООРД/OLP_R23_NVD11_BASE.rvt
// file.Version 2023
```

The structure is read through the Revit Server REST API from the servers of `RSN.ini` of each installed version
of Revit Server, as the "Open" dialog of Revit shows them. Other servers can be given for some versions:

```C#
RSN.Servers = new Dictionary<string, string[]> { ["2024"] = ["srv4", "extrevit3"] }; // instead of RSN.ini for 2024
```

`RSN.WriteStructureAsync` refreshes the file without a window. A server or folder that could not be read keeps what the file had,
and the file stays as it was if the reading is cancelled.

```C#
var progress = new RevitServerProgress(); // ServersListed of ServerCount, then ProjectsRead of ProjectsFound

RevitServerStructure structure = await RSN.WriteStructureAsync("2023", progress: progress, cancellation: cancellation);
await RSN.WriteStructureAsync();                                       // every version
await RSN.WriteStructureAsync("2023", "srv4");                         // one server
await RSN.WriteStructureAsync("2023", "srv4", "Новая дорога 11/00_КООРД"); // one project or folder

// structure.ServerCount 3
// structure.Errors      Revit 2023, srv4, |Project|Folder: the server did not answer
```

## Converters

`xmlns:converters="clr-namespace:BIMPlugins.Windows.Converters;assembly=BIMPlugins.Windows"`

| Converter | |
|---|---|
| `EqualsToVisibilityConverter` | Visible if the value equals `ConverterParameter` |
| `NullableToBoolConverter` | `true` if the value is not null |
| `StringToBoolConverter` | `true` if the value equals `ConverterParameter`; back, `true` sets the parameter |
| `EnumToLocalizedStringConverter` | Enum value as localized text |
| `ViewDuplicateOptionToStringConverter` | `ViewDuplicateOption` as text |
| `RasterQualityTypeToStringConverter` | `RasterQualityType` as text |
| `ColorDepthTypeToStringConverter` | `ColorDepthType` as text |
| `RevitColorToSolidColorBrushConverter` | Revit `Color` as a brush |
| `EscapeUnderscoreConverter` | Keeps `_` in Label, Button and CheckBox text, which otherwise take it as an access key: `A_101` shows as `A_101`, not `A101` |
| `FilePathToFileNameConverter` | `C:\Clashes\report.xml` as `report.xml` |
| `NumberToPercentConverter` | `42` as `42%` |
| `ImageOnLoadConverter` | Image from a file path without locking the file |

## Behaviors

Two-way binding of selected items:

```xml
xmlns:behaviors="clr-namespace:BIMPlugins.Windows.Behaviors;assembly=BIMPlugins.Windows"

<DataGrid behaviors:DataGridBehavior.SelectedItems="{Binding SelectedRows}" />
<ListBox SelectionMode="Extended" behaviors:ListBoxBehavior.SelectedItems="{Binding SelectedItems}" />
```

## Validation

`NotEmptyValidationRule` — required field.

## License

This project is [licensed](https://github.com/Samveyil/BIMPlugins.Windows/blob/master/LICENSE.txt) under the [MIT License](https://en.wikipedia.org/wiki/MIT_License).

---

Do you like this project? Please [star this project on GitHub](https://github.com/Samveyil/BIMPlugins.Windows/stargazers)!
