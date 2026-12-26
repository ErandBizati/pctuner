# Third-party notices

PcTuner's own code is under the [MIT licence](LICENSE). The items below are not PcTuner's own and keep
their own terms.

## Shipped with the program

### Plus Jakarta Sans (font)

- Files: `src/PcTuner.App/Fonts/PlusJakartaSans-Regular.ttf`, `-SemiBold.ttf`, `-Bold.ttf`.
- Copyright 2020 The Plus Jakarta Sans Project Authors (https://github.com/tokotype/PlusJakartaSans).
- Licence: SIL Open Font License, Version 1.1. The full text is in `src/PcTuner.App/Fonts/OFL.txt`, which is
  copied into every build beside the program (`Fonts\OFL.txt`) and sits beside the website copies.
- These are **modified versions**: static weights made from the variable font, with its tabular figures as
  the default figures and a wider space. The shipped `OFL.txt` declares no Reserved Font Name, so the
  modified files keep the family name (worth one look at the upstream repository's own licence file before
  publishing). They remain under the Open Font License; the MIT licence does not
  apply to them. They are not sold on their own.

Nothing else is bundled: no NuGet package ships in the program.

## Used at build or test time only (not redistributed)

| Package | Version | Licence |
|---|---|---|
| Microsoft.NET.Test.Sdk | 17.14.1 | MIT |
| xunit | 2.9.3 | Apache-2.0 |
| xunit.runner.visualstudio | 3.1.4 | Apache-2.0 |

The program runs on .NET 10 (MIT). A published build carries a copy of the .NET runtime; its licence
and notices are in the `licences` folder beside the program.

## Called on the user's PC, not included

- **NVIDIA Management Library** (`nvml.dll`): installed with NVIDIA's graphics driver. PcTuner loads the copy
  already on the PC to read load, temperature, power and fan speed. No NVIDIA file is in this repository.
- **Windows' own libraries**, called through their documented interfaces.

## Data and references

- **PCI vendor numbers.** `src/PcTuner.Core/Machine/GraphicsCards.cs` maps about two dozen board makers'
  PCI vendor numbers to their names, checked against the public PCI ID list (https://pci-ids.ucw.cz). These
  are plain facts; no part of that list's file is included.
- **The drawings of graphics cards, processors and memory** (`CardCatalogue.cs`, `ProcessorCatalogue.cs`)
  are the project's own: each model is one line of measures (length, height, fans, sockets) gathered from
  makers' pages and reviews. No maker's model file, picture or logo is included; the lettering on a drawn
  part is plain text.
- **Intel PresentMon** was read to check which Windows events mark a presented frame
  (`src/PcTuner.Core/Frames/EtwSession.cs` names the files). No PresentMon code is included.
- **The research notes** in `reports/` and `research_notes/` quote passages from the pages they cite, each
  with its source. Most are a sentence; the longest are two passages of about 350 and 420 characters from
  Microsoft's documentation.
- **The program icon** is drawn by `tools/make-icon.py`, written for this project.

## Trademarks

Names of processors, graphics cards, board makers, Windows, and of programs and games that appear in the
code, the demo data, the documentation or the screenshots belong to their owners. They are used only to say
what a part or a program is. PcTuner is not affiliated with or endorsed by any of them. The screenshots show
the built-in demo data; the game folders named in the Storage demo are examples, not a claim about anyone's PC.
