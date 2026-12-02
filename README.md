# Yarn Design Editor

A Rhino 8 plugin for placing electronic yarns on a garment. The garment comes from CLO 3D: its flat pattern pieces and its draped 3D shape. You place yarns on the flat pattern in the plugin's panel, and Rhino shows them on the 3D garment. The plugin checks each yarn, generates the wires between the yarns, and has an assistant that suggests where each kind of yarn fits.

This is a research prototype. The yarn specifications, the wiring rules, and the assistant's rules are placeholders unless a data file names a source. Do not use its output for fabrication.

## What you need

- Windows with Rhino 8. Developed and tested with Rhino 8.35.
- To build from source: the .NET 8 SDK or newer.
- To bring in your own garment: CLO 3D. Sample garments are in `sample/`.

## Install the built plugin

1. Download `YarnDesignEditor-0.1.0.zip` from the Releases page of this repository.
2. Right click the zip, open Properties, and tick "Unblock" if Windows shows it. Then unzip it to a folder that you keep.
3. Start Rhino 8 and drag `YarnDesignEditor.rhp` into the Rhino window. Rhino remembers the plugin.
4. Type `YarnEditor` in Rhino's command line. The Yarn Editor panel opens.

## First steps

1. Press "Import CLO garment..." and pick `sample/clo/OBJ.obj`. The pattern file next to it is found by itself. The flat panels show in the panel, and the garment in Rhino's viewport.
2. Click a yarn in the library. Click a panel where its circuit should go, move the mouse to turn the yarn, and click again to place it.
3. Place a Microcontroller Yarn and a few others, then press "Generate wires".
4. "Assistant" opens a guide in three steps: say what the garment should do, place the yarns it lists in the regions it outlines, and go through its checklist.

Other controls:

- "Array" places rows and columns of the picked yarn.
- "Keep-out region" draws a region where no yarn and no wire may go.
- "Fill region" spreads several yarns of the picked type over a region.
- "Add pose..." adds the same garment exported from CLO in another pose. Stretch is checked over all poses.
- "Show stretch" colours the panels by how much the fabric stretches.
- "Save design..." and "Load design..." write and read the yarns as a JSON file, apart from the Rhino file.

A yarn that breaks a rule is kept and gets a red "!" mark. Move the mouse over the mark to read the problem.

## Your own garment from CLO

Run `tools/clo/export_for_yarn_editor.py` inside CLO 3D, from its Python script window. It asks for a folder and writes the garment's OBJ, with the avatar, and its pattern JSON there. Import that OBJ in the plugin.

## Build from source

```
dotnet build src/RhinoPlugin/RhinoPlugin.csproj
```

The plugin is written to `src/RhinoPlugin/bin/Debug/net7.0/YarnDesignEditor.rhp`, with `YarnDesignEditor.Core.dll` next to it. Close Rhino before you build again: Rhino locks the plugin file while it is loaded.

## Tests

```
dotnet test tests/Core.Tests/Core.Tests.csproj
```

The tests cover the code in `src/Core` and read the garments in `sample/`. They do not need Rhino. The code in `src/RhinoPlugin` has no automatic tests.

## What is where

```
src/Core/          data model, mapping between 2D and 3D, seams, checks, wiring, the assistant's rules
                   no reference to Rhino
src/RhinoPlugin/   the Rhino command, the panel, the 2D canvas, the 3D preview, storage in the document
tests/Core.Tests/  unit tests for Core
sample/            five exports from CLO 3D: an OBJ and a pattern JSON each
tools/clo/         the export script to run inside CLO 3D
tools/icons/       the script that draws the yarn's strands into the library pictures
```

Data files that you may want to change:

- `src/Core/YarnLibrary.json`: the yarn types and their values.
- `src/Core/Guide.json`: what the assistant offers and where it suggests each yarn type. All of it is a placeholder draft.

## Notes

- Comments in the code refer to `DESIGN.md` and `AGENTS.md`. These are the project's working notes and are not part of this repository.
- The sample garments were exported from CLO 3D and include a CLO avatar. They are here to try and to test this plugin.
- The electronic yarns are those of the Circuit2Yarn toolkit.
