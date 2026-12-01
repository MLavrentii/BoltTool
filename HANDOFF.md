# Bolt Tool – complete handoff

This file is written so that another assistant (or developer) can continue the work without the earlier
conversation. Read sections 1–4 first; section 8 is the list of work that is still open.

---

## 1. What this project is

An AutoCAD plugin (C#, WPF) that generates **blocks of bolts, nuts and washers** and complete bolted
connections, with a live preview, and a tightening-torque calculator.

- **Target:** AutoCAD 2027, .NET 10 (`net10.0-windows`), x64, Windows.
- **Assembly:** `BoltTool.dll`, root namespace `BoltToolApp`.
- **Repository:** `https://github.com/MLavrentii/BoltTool` (the owner pushes from VS Code).
- **Important rule from the owner:** no company name anywhere in the project (code, docs, names).
- **UI languages:** English (default) and Japanese.

## 2. Current state – read this before touching the code

| State | What |
|---|---|
| **Last commit** | `0a133df` ("Clean from WS"). Everything below is in the working tree, **not committed yet**. |
| **Working tree** | Claude's "v2 element stack" rewrite **plus** a review patch made in ChatGPT on 2026-11-11 (see `REVIEW_20261111.md` and `PATCH_INSTRUCTIONS.txt`). |
| **Build** | The working tree **compiles**: `bin\Release\net10.0-windows\BoltTool.dll` (2026-11-11) is newer than every source file and contains the review-patch code (`OnFitView`, `mm (2D)` label, `StackMover`). |
| **Not confirmed** | Whether the new DLL was installed with `install.bat` and tested in AutoCAD; whether `tests/BoltTool.CoreTests.csproj` was run (`dotnet run --project tests\BoltTool.CoreTests.csproj -c Release`). |

Next job: run the regression tests, `install.bat`, the acceptance test list in `REVIEW_20261111.md`, then commit.

## 3. Build, install, test

```
build.bat                      -> dotnet build -c Release (AcadDir = C:\Program Files\Autodesk\AutoCAD 2027)
build.bat "D:\path\AutoCAD 2027"   if AutoCAD is elsewhere
install.bat                    -> copies bin\Release\net10.0-windows\BoltTool.* + PackageContents.xml to
                                  %APPDATA%\Autodesk\ApplicationPlugins\BoltTool.bundle\   (AutoCAD must be closed)
uninstall.bat                  -> removes that bundle
```

- AutoCAD must be closed to replace the DLL. After a build always run `install.bat`.
- Delete `bin` and `obj` before the first v2 build (the assembly and namespace were renamed earlier).
- An old bundle `%APPDATA%\Autodesk\ApplicationPlugins\WS.BoltTool.bundle` may still exist on the owner's PC.
  It must be deleted, otherwise the old plugin loads too (symptom: window title contains a company name).
- References (not copied to output): `accoremgd`, `acdbmgd`, `acmgd`, `AcWindows`, `AdWindows` from `$(AcadDir)`.
- .NET 8 / AutoCAD 2025–2026: `dotnet build -c Release -p:TargetFramework=net8.0-windows -p:AcadDir="..."` (untested).

Commands in AutoCAD: `BOLTTOOL` (window), `BOLTEDIT` (edit a placed block), `BOLTTORQUE` (window on torque tab).
A ribbon tab "Bolt Tool" with three buttons is added at load.

## 4. Architecture

```
BoltTool.csproj, build.bat, install.bat, uninstall.bat, PackageContents.xml
Commands.cs                    plugin start-up (IExtensionApplication), commands, window <-> command hand-over
Data/
  Standards.cs                 PartKind enum + names/codes, SizeRow (dims per size), ISO and JIS tables M3–M48,
                               standard lengths, thread length; tables are written to and read from
                               %APPDATA%\BoltTool\standard_ISO.json / standard_JIS.json (user-editable)
  BoltJob.cs                   ALL parameters of a block (see 5). StackItem. JSON <-> XData.
  Settings.cs                  last job (settings.json), UiState (ui.json), language.txt, default lengths
Geometry/
  Mesh.cs                      Vec3, Mat3 (View matrix), welded triangle mesh, Loft() = revolve whose profile
                               may depend on the angle (hexagons, chamfers, sockets, flange)
  PartBuilder.cs               meshes of every part, helical thread, ComputeLayout() (positions along the axis)
  StackMover.cs                moving / swapping elements along the bolt (Ctrl+drag), "usual order" sort
  HiddenLineRenderer.cs        orthographic hidden-line removal -> 2D polylines; overkill merge; thread
                               conventions; convex-hull wipeout outline per part group
Cad/
  BlockFactory.cs              creates/reuses block definitions (2D lines + wipeouts, or 3D SubDMesh/solid),
                               block naming, base-point positions
  AssemblyEditor.cs            insert with a jig (one or several linked blocks), Apply() = regenerate a placed
                               block and its linked set
  LengthGripOverrule.cs        GripOverrule on BlockReference: custom stretch grips, applied on CommandEnded
  LayerUtil.cs                 layers, linetype, RegApp, XDataUtil (job JSON in XData, app name BT_BOLTTOOL)
Torque/
  TorqueCalculator.cs          VDI 2230 and JIS B 1083 methods, classes, finishes, materials
UI/
  BoltToolWindow.xaml(.cs)     the window: tabs Part / Assembly / View & Block / Torque, preview on the right
  PreviewControl.cs            custom-drawn preview with all mouse interaction
  StackDiagramControl.cs       small side-view diagram of the connection
  LegendControl.cs             picture explaining the dimension letters
  Loc.cs                       English/Japanese texts and tooltips
  RibbonUi.cs                  ribbon tab
docs/                          test renders (engine_test_render.png, overkill_before_after.png), screenshot.png
README.md                      user manual
```

### Conventions that everything relies on

- **Model axis:** the bolt axis is **+X**. The top of the bolt head (start of a threaded rod) is at x = 0,
  the shank runs toward +X.
- **View:** `Mat3.View(azimuth, elevation, spin)` maps model -> screen (x right, y up, z toward viewer).
  az 0 / el 0 = side view with the head on the left; az +90 = looking at the head; az −90 = thread end;
  el 90 = top; isometric = az ±45 / el 35.264. `spin` turns the hexagon about the axis.
- **A 2D block is exactly the projected drawing**, scaled by `job.Scale`, shifted so the chosen base point is at 0,0.
  `BlockFactory.Local(job, x)` gives the block-local vector of axial position x.
- **Block entities:** lines on layer `0`, colour / linetype / lineweight **ByBlock**; wipeouts on the chosen
  wipeout layer (default `01_WIPEOUT`), created first so they sit under the lines.
- **Roles:** every block reference stores the full job JSON in XData plus `Role`:
  `single` (one part), `assembly` (whole connection in one block), `bolt`, or the **Id of a stack element**
  (`e1`, `e2`, …) for linked separate blocks. Linked blocks share `AssemblyId`.
- **Texts:** the English string is the key. `Loc.T("text")`, `Loc.F("text {0}", args)`. Static XAML texts are
  translated by `Loc.Apply(window)`, tooltips by control name in `Loc.Tips`. Adding a text = add one entry to
  the `J` dictionary in `Loc.cs`. **Duplicate keys in those dictionaries crash at start-up.**
- **`_loading` flag** in the window: set it while changing controls from code so handlers do not fire.

## 5. Data model (`Data/BoltJob.cs`)

```
Standard (ISO/JIS), Size ("M12"), Kind (PartKind), Length, BasePoint
IsAssembly, ClampLength, AutoLength, MinProtrusionPitches, SeparateBlocks, StickToBoltEnd
Stack : List<StackItem>          // washers and nuts in physical order, head -> bolt end
    StackItem { Id, Kind, Side (Head | Nut), Gap, Thickness (0 = standard), OuterD (0 = standard) }
Azimuth, Elevation, Spin, Thread (None/Simplified/Detailed), HiddenLines, Output (View2D/Mesh3D/Solid3D), ViewSnap
Scale, Wipeout, WipeoutLayer, SnapLengthToStandard
AssemblyId, Role
// legacy, only read for migration: HeadWasher, NutWasher, Spring, NutKind, NutCount
```

- `EnsureStack()` must be called before using `Stack` (builds it from the legacy fields when null, sorts
  head-side items first, assigns ids, rejects NaN / infinity / negative values).
- **Gap rule (changed by the review patch):** `ClampLength` is always the solid thickness of the clamped parts.
  Every `StackItem.Gap` – also the first nut-side one – is the empty space directly in front of that element.
  Editing or dragging gaps never changes `ClampLength`.
- **Dragging (`StackMover`):** a group stops at contact; the clamped parts are a barrier (no swap across them,
  a selection spanning both sides cannot move). Dragging the last head-side element outward moves the plate
  and the whole nut side with it. Same-side swaps show the green ghost.
- `PartBuilder.ComputeLayout(job)` -> `Layout { Parts[], BoltLength, Required, UnderHead, ClampStart,
  ClampEnd, StackEnd, BoltEnd, HasNutSide, Warning }`. `Parts[0]` is always the bolt (or the single part).
- Bolt length: automatic = next standard length ≥ `Required` (= end of the last element + protrusion); manual = `Length`.
- Block cache key version `v5`: full-precision dimensions + the complete size-table row.

## 6. What exists (feature list)

### Built and run on the owner's PC (commit `0a133df` and earlier)
- Parts: hex bolt (partial / full thread), socket head cap screw, threaded rod, hex nut, thin nut, plain
  washer, large washer, spring washer; ISO and JIS tables.
- 2D views with hidden-line removal, any direction; 3D mesh / solid output; simplified or helical thread.
- Wipeout per part (convex outline); head and shank get separate wipeouts.
- Overkill clean-up of duplicate / overlapping lines.
- Window with live preview: orbit by drag, joystick, zoom, pan, arrow keys (1°, Shift 15°, Ctrl 0.1°),
  view presets, view-angle snapping, Ctrl+Z / Ctrl+Y undo of settings, Esc to unselect.
- Assembly with fixed washer / spring / nut options (old model), linked separate blocks or one block.
- Ctrl+click / Ctrl+drag of washers and nuts along the bolt with a distance label (old "offset" model).
- Stretch grips in the drawing (bolt length, clamp length), `BOLTEDIT`.
- Torque calculator (simplified VDI 2230), English / Japanese UI with tooltips, dimension legend.
- Autoload bundle, ribbon tab, window state and settings remembered between sessions.

### In the working tree – compiles, not yet confirmed in AutoCAD ("v2 element stack" + review patch)
1. **Element list** replaces the fixed washer / spring / nut boxes: free order, any number of elements on
   either side, per-element thickness, outer diameter and gap, presets (usual set, double nut with two equal
   nuts, spring both sides, tapped hole), "sort to usual order", "close all gaps". Built in code in
   `RebuildStackUi()`.
2. **New part** `FlangeNut` (dimensions approximated: flange Ø = 2.1·d + 1.3, height = d).
3. **Spring washer drawn flat** inside an assembly (was drawn with its free rise and poked into neighbours).
4. **Move / swap by dragging** (`StackMover.Move`): stop at contact; pulled ≥ max(half the neighbour, 2.5 mm)
   further, a green "ghost" outline shows the landing place; release swaps the order.
5. **Several distance labels** for a multi-selection, each clickable to type a value.
6. **Preview grips are draggable** (bolt length / clamp length).
7. **Grips in the drawing:** "len" at the bolt tip (length only); "clamp" on the rim of the first nut-side
   element at its contact face (moves the nut side, bolt length follows).
8. **Base points:** head top, head-side contact face (`ClampHead`), nut-side contact face (`ClampNut`), bolt tip.
9. **Sticky view frame:** the preview no longer refits / re-zooms when settings change.
10. **Measuring:** Shift+click two snapped points -> green dimension with arrows. **Save JPG** button.
11. **Protrusion** can be typed in pitches or in mm. **Length box** on the Part tab always shows the current
    bolt length; choosing a value switches an assembly to manual length.
12. **Diagram** (`StackDiagramControl`) on the Assembly and View & Block tabs.
13. **Hand cursor fix:** the `Cursor="Hand"` moved from the TabItem style to the tab header border.
14. **Torque:** method switch VDI 2230 / JIS B 1083 (T = K·d·F, K shown), property-class usage notes,
    JIS materials, conductor materials with a warning note.
15. **Review patch (ChatGPT, 2026-11-11):** clamp thickness separated from gaps (see 5), `Fit view` button,
    `L` / `Clamp` labels on the preview grips, numeric validation, measurements labelled `mm (2D)`, torque texts
    reworded (70 % is an example, conductor result = mechanical estimate only), block cache key v5,
    `install.bat` rewritten (rebuilds, stages, swaps the bundle, keeps `BoltTool.bundle.previous`, renames an old
    `WS.BoltTool.bundle` to `.disabled`), regression tests in `tests/`.
16. **Channel nut (2026-11-12, not compiled yet):** `PartKind.ChannelNut` for 41 mm strut channel (ダクターチャンネル): rectangle 35 × 20 × 0.8·d (M ≤ 16; 40 long above), two opposite corners cut, two V-grooves on the face that grips the channel lips (`PartBuilder.BuildChannelNut`, `Mesh.LoftAngles`). Dimensions are an approximation (catalogue M10 nut 35 × 20 × 8). Preset "Channel nut set" = spring washer + large washer under the head, channel nut on the nut side. `PartKind.ChannelNutHolder` = 翼型ナット + 固定ブロック (from the installation drawing): holder plate 46 × 28 × 2 mm along the channel with V-notches and two wing tabs, Ø18 collar in the slot (height = lip thickness, default 2.5, changed via the T override), metal channel nut below (`BuildChannelNutHolder`, `Mesh.MirroredX`). The "Channel nut set" preset uses it. Holder dimensions are approximations – verify with the maker.
17. **Clamp squeeze + label (2026-11-12, not compiled yet):** `ClampLength` may be 0. Ctrl+dragging the first nut-side element toward the head first uses up its gap, then reduces `ClampLength` (down to 0) instead of stopping at the clamp face (`StackMover.MoveLimits` lo = -(gap + clamp), `Move` squeeze). The red label in the preview now shows the distance from the element just before the selected one (or from under the head). Checked in `tests/Program.cs`.

18. **Block names + saved sets (2026-11-26, not compiled yet):**
    - `BoltJob.NameStyle` (`BlockNameStyle.Simple` default / `Full` = old `BT_…_HASH` / `SetName`), combo `NameStyleBox`
      on View & Block with a live preview line (`UpdateNamePreview`). `BlockFactory.SimpleName()` ->
      `<d>x<L>_<letters>[_<view>]`, letters from `PartKindInfo.ShortCode` (B, Bf, Sc, R, N, Nt, Nf, W, Wl, S, ChN, ChNH),
      bolt first, then elements by X. `BlockFactory.SimpleCode(job)` = the same without view.
    - Simple / SetName names are made unique with `_2`, `_3`; the geometry hash is kept in the block comment as
      `[BT:<hash>]` and an existing block with the same tag is reused.
    - Saved sets: `Data/SavedSets.cs`, file `%APPDATA%\BoltTool\saved_sets.json` (`SavedSet { Name, Comment, Code,
      Saved, Job }`). UI on top of the Assembly tab (`SetBox`, Load / Save… / Delete, `SetInfoText`). Save dialog built in
      code (`OnSetSave`): name (default = code), read-only contents (`Summary`), comment. Load (`OnSetLoad`) keeps the
      current view / block / name settings and sets `job.SetName / SetComment / SetCode`.
    - SetName style is used only while `SimpleCode(job) == SetCode`; separate blocks get `<set>_<simple>`; the comment
      goes into the block description.
19. **Thread start line (2026-11-26, not compiled yet):** `BoltJob.ThreadStartLine` (default true, `ThreadStartCheck`
    under Thread on the Part tab). `ThreadInfo.MarkOnly` = thread style None on a partial bolt: only the start line, no
    root lines. `HiddenLineRenderer.Render(..., threadStartLine)`; the line is now `LineStyle.Visible` (was Thin).
    Part of the block cache key.
20. **Name style SizeOnly (2026-11-26):** `BlockNameStyle.SizeOnly` -> `BlockFactory.SizeOnlyName(simple)`: drops the letters
    when the name has a length (`12x40_BWSN_ISO` -> `12x40_ISO`), keeps `12_N`. Collisions -> `_2`.
21. **Name style Custom (2026-11-26):** `BlockNameStyle.Custom` + `BoltJob.CustomName`, text box `CustomNameBox` (shown only
    for Custom, live preview via `OnCustomNameTyped`). `BlockFactory.CustomBlockName()` cleans it; separate blocks get
    `<name>_<simple>`; empty -> simple name; collisions -> `_2`.
22. **Measure modes (2026-11-26):** `PreviewControl.MeasureMode` (Aligned, Horizontal, Vertical, AlongAxis, AcrossAxis), combo
    `MeasureModeBox` in the bar under the preview. Linear dims drawn by `DrawMeasure` (extension lines + offset dimension
    line). AlongAxis divides by the projected axis length (= real axial distance for points on the outline).
23. **Base point Under head in assemblies (2026-11-26):** `BasePoint.UnderHead` added to the assembly list (was mapped to ClampHead).
24. **Thread length b override (2026-11-26):** `BoltJob.ThreadLength` (0 = standard), `ThreadLenBox` + hint on the Part tab
    (partial bolts only). `StandardTable.ThreadLength(kind, r, L, custom)`; `BuildPart/BuildLayout/BuildBolt(..., threadLength)`;
    in the block cache key and the preview mesh key. Possible next step: a draggable "thread start" grip in the preview.
25. **No value changes by mouse wheel (2026-11-26):** `OnPreviewWheel` (registered on the window with handledEventsToo)
    swallows the wheel over closed combo boxes (also editable ones) and sliders and re-raises it on the surrounding
    ScrollViewer, so the page scrolls instead. Open drop-down lists and the preview zoom are unaffected.
26. **Thread length editing (2026-11-26):** `ThreadLenBox` always shows the b in use (`SetText` in UpdateDependent); edited only via
    `OnThreadLen` (Enter / LostFocus) – NOT in ReadControls, otherwise a changed bolt length would freeze the old standard
    value. Typing the standard value or emptying the box = standard (0). "Back to standard" button. Custom b is clamped to
    `MinThreadLength` (tip chamfer + 2 P) .. L (fixes the folded profile for very short threads); plain shank < 0.5 P is
    dropped. `ComputeLayout` warns when the first nut-side nut sits on the unthreaded shank.
27. **Measure mode Auto (2026-11-26, default):** `MeasureMode.Auto` -> `AutoMode()` picks AlongAxis / AcrossAxis by the larger
    component (= horizontal / vertical in the side view); end views fall back to screen horizontal / vertical.
28. **Re-save / overwrite sets (2026-11-26):** the Save dialog name is an editable ComboBox of all saved sets. Pre-filled with the
    last loaded / saved set (`job.SetName`), else the set chosen in `SetBox`, else the code. Picking a set fills its comment;
    a red line warns when the name exists; overwriting always asks (MessageBox). Wheel over the closed name list is ignored.
29. **Reset element sizes on size change (2026-11-26):** `SizeResetCheck` under Size (UiState.ResetOnSizeChange, default true).
    `OnSizeChanged` clears StackItem.Thickness / OuterD and job.ThreadLength; gaps stay.
30. **Size label in the diagram (2026-11-26):** `StackDiagramControl` draws "M12×60" (bolt length; part alone: "M12") at the
    left, the drawing is shifted right by the label width.
31. **Dynamic block (2026-12-01, NOT TESTED):** `BoltJob.Dynamic`, `DynamicCheck` on View & Block. Only for a one-block 2D
    assembly with nut-side parts (`BlockFactory.DynamicApplies`). `GetOrCreate` then renders fixed parts (bolt + head side)
    and the nut side separately; nut-side lines / wipeouts go on temp layers `BT_DYN_MOVE` / `BT_DYN_MOVEW`.
    `Commands.QueueDynamic` (from BT_BOLTINSERT / BT_BOLTMAKE / BT_BOLTUPDATE) creates the definition, and if it is not
    dynamic yet sends `DynamicBlockMaker.Script` (AutoLISP: -BEDIT, UCS W, OSMODE 0, BPARAMETER _Linear start=ClampStart rim,
    end=first nut-side part rim, label; "1" grip if asked; BACTIONTOOL _Move with (ssget "_A" temp layers); CHPROP back
    to 0 / wipeout layer; BSAVE; BCLOSE; -PURGE temp layers) followed by the same command again. `_dynTried` prevents loops;
    BLOCKEDITOR=1 on return -> error message. Plugin grips are skipped for dynamic refs. BOLTEDIT reads the "Distance*"
    property -> ClampLength = dist / axisFactor - first gap. Unknowns to check in AutoCAD: exact BPARAMETER / BACTIONTOOL
    prompt order, whether ssget "_A" sees the Block Editor entities and the parameter (DXF BLOCKLINEARPARAMETER), whether
    the block comment survives BSAVE (simple names find the block by the [BT:hash] tag in the comment).
32. **3D dynamic block (2026-12-01, NOT TESTED):** `DynamicApplies` no longer requires 2D. For Mesh3D / Solid3D `GetOrCreate`
    calls `Write3D` twice (fixed parts, then nut-side parts on `BT_DYN_MOVE`); same script, parameter along block X with
    the rim offset in +Y (Z = 0).
33. **Dynamic block crash fix attempt (2026-12-01):** first version (whole Block Editor run inside one AutoLISP (progn (command
    "-BEDIT" …) …)) CRASHED AutoCAD 2027 right after the Block Editor opened. Now: the script is plain command-line input
    (one answer per line via SendStringToExecute, like typing), only small helper LISP lines; the block is renamed to
    `BT_DYNTMP_xxxxxxxx` for the run and renamed back by `RestoreDynName` in the continuation command; every step appends
    to `%APPDATA%\BoltTool\dynamic_log.txt` (steps 1–9 + OK / FAILED from .NET). The window no longer reads the layer
    table while a command / the Block Editor is active (possible crash source: modeless window touching the DB).
    If it still crashes: check the last step in dynamic_log.txt.
34. **Dynamic block v3 (2026-12-01):** v2 opened the Block Editor and created the parameter, but BACTIONTOOL then asked the
    user to pick the parameter and the objects (the AutoLISP answers (bt:par)/(bt:mov) were not accepted). Now the script
    only does -BEDIT, then the plugin command `BT_DYNBUILD` (runs inside the Block Editor, command context): UCS W,
    BPARAMETER via `ed.Command(Point3d…)`, finds the new parameter (new object whose class name contains
    "LinearParameter", fallback "Parameter") and the objects on BT_DYN_MOVE*, calls
    `ed.Command("_.BACTIONTOOL", "_Move", paramId, "", SelectionSet, "")`, moves the objects back to layer 0 / wipeout layer.
    Then the script does BSAVE, BCLOSE, purge, continuation. Log lines 3–6 come from BT_DYNBUILD (incl. class names of the
    new objects).
35. **Dynamic block names (2026-12-01):** the user saw a meaningless name (the BT_DYNTMP_ temp name was never renamed back
    because the continuation command got eaten by the manual prompts). Now the block keeps its real name during the
    Block Editor run; only names with spaces get a temporary form (spaces -> _), restored by `RestoreDynName`.
    Dynamic blocks get `_DYN` (Simple / SizeOnly / SetName: at the end; Full: after the view code; Custom: unchanged).
36. **Grip-count prompt (2026-12-01):** AutoCAD 2027 (JP) asks "グリップの数を入力 [0/1/2] <2>" after the label location, and
    Editor.Command waits for the user when an answer is missing (a later ed.Command("1") does not answer it; CMDACTIVE is
    always on inside BT_DYNBUILD). Now all answers go in one call: BPARAMETER _Linear s e l "1". The CmdActive loops were
    removed (an extra "" could repeat a command). The Block Editor cannot be hidden – it opens and closes for a moment.
37. **Parameter pick (2026-12-01):** BPARAMETER with "1" grip works (screenshot: 距離1 with one grip at the nut side). BACTIONTOOL
    still asked "パラメータを選択" – an ObjectId is not accepted there. Now ZOOM E, then the parameter is picked by its label
    point (Point3d l) in the same ed.Command call; objects still as SelectionSet. If objects are asked next, try SELECT ss
    first and "_P" in BACTIONTOOL. No public API creates dynamic parameters/actions without the Block Editor (ObjectARX does
    not expose AcDbBlockParameter / AcDbEvalGraph authoring); alternative = template DWG with a pre-made dynamic block.
38. **Move action by prompt events (2026-12-01):** v4 created the parameter but no action (BACTIONTOOL answers in a fixed
    order did not match). `BT_DYNBUILD` is now `async void` and uses `ed.CommandAsync` step by step; Editor.PromptingFor*
    events tell which prompt is open (entity -> label point l, selection -> SelectionSet + "", point -> "" (default
    <Second>) then l, other -> ""). Loop while a prompt was seen / CommandInProgress contains BACTION. Every prompt is
    logged. BSAVE / BCLOSE / purge / continuation are queued by BT_DYNBUILD at its end (`FinishScript` +
    `PendingContinue`), so queued text can never be read as an answer while the async command waits.
39. **Select-objects prompt (2026-12-01):** v5 test: parameter picked, then BACTIONTOOL stayed at "オブジェクトを選択" (no prompt event
    raised for it), the loop ended, and the queued BSAVE / BCLOSE / (command …) were read as selection input
    ("*選択無効*", "関数は取り消されました"). Now: prompt kind also from the prompt text (パラメータを選択 / オブジェクト / parameter /
    object); an unreported prompt is assumed to be the parameter until picked, then the objects until given; every step
    logs CommandInProgress; FinishScript starts with Esc Esc so a prompt left open is closed first.
40. **Parameter-point prompt (2026-12-01):** v6 still gave a block with only the parameter. Most likely order in 2027:
    parameter -> objects -> "parameter point [sTart/Second] <Second>", the last one again without a prompt event, so the
    loop stopped and the Esc Esc of FinishScript cancelled BACTIONTOOL before it was created. Now after the objects an
    unreported prompt is answered with "_Second" (keyword; harmless "unknown command" if nothing is open, an Enter
    would repeat the last command). Log line 5 lists objects created by BACTIONTOOL ("none" = no action).
    If this still fails: get dynamic_log.txt / F2 history from the user before changing more. Plan B: select the parts
    with "_ALL" while the other layers are frozen (pure typed input).
41. **Dynamic block WORKS (2026-12-01, confirmed by the owner in AutoCAD 2027 JP):** version of item 40 (parameter by label
    point, objects as SelectionSet, unreported "parameter point" answered with "_Second"). Still open: min / max limit on
    the parameter (nut side can be dragged past the head side), 3D dynamic not yet confirmed.

## 7. Things to check next

- Run `tests/BoltTool.CoreTests.csproj` (no AutoCAD needed) and fix any failing check.
- Runtime in AutoCAD: language switch (rebuilds lists), Ctrl+drag swap, typing into the T / Ø / gap boxes,
  grip drag in the preview, `BOLTEDIT` on a block placed with v2, insert of a linked set.
- `StickToBoltEnd` + length grip still adds the length change to `ClampLength` (plate thickness). With the new
  gap rule it is probably more correct to add it to the first nut-side gap instead – decide and adjust in
  `LengthGripOverrule.Process` and `BoltToolWindow.OnGripDrag`.

## 8. Not done / open

### Asked for by the owner, not delivered
- **Real AutoCAD dynamic blocks.** Working in 2D since 2026-12-01 (items 31–41). No value set (min / max) on the
  parameter yet; only the nut side moves (bolt length not dynamic); 3D not confirmed.
- **Torque table for electrical terminals / busbars.** No verifiable public table was found, so none was
  added; only a warning note for conductor materials. Needs real values from JIS C 8201 / equipment makers.
- **Different thread size per element** (e.g. another size of washer on the same bolt). Only thickness and
  outer diameter can be overridden per element.
- **Bolt with captive washer (SEMS), nyloc nut, flange bolt, countersunk screw.** Only the flange nut was added.
- **Custom block name / prefix.** Names are automatic (`BT_<std>_<code>_<size>_<view>_<hash>`).

### Known weaknesses
- Dimension tables were typed from memory and never checked against the standards, especially JIS head /
  nut sizes and spring washers. Flange-nut dimensions are a formula.
- Friction coefficients, permissible surface pressures and the property-class usage notes are typical values /
  common practice, unverified.
- Wipeouts are convex hulls without holes: a washer's or nut's wipeout also covers its hole in end views.
- 3D solid output is a faceted conversion of the mesh; with helical thread it usually stays a mesh.
- Japanese texts are unreviewed machine-quality translations.
- Blocks placed before v2 use old role names; editing them drops and re-creates their washers / nuts.
- Measuring snaps only to polyline vertices (corners and tessellation points), not to midpoints or centres,
  and measurements are cleared whenever the view or the parts change.
- The preview hint text is three lines at the top left and can overlap the drawing.
- Whether AutoCAD passes Ctrl+Z and Esc through to the modeless window was never confirmed.

### Ideas
- Dock the window as a palette (PaletteSet).
- Leader / label with the designation next to an inserted bolt.
- Bill-of-materials attributes on the blocks.

## 9. Owner's standing preferences

- Keep the UI clean and easy to understand; explanations as tooltips.
- All block lines on layer 0 ByBlock; wipeout layer selectable, default `01_WIPEOUT`.
- Block origin on the bolt axis at a contact point.
- English default language; Japanese available.
- No company name in the project.
- He builds with `build.bat`, installs with `install.bat`, commits and pushes from VS Code (Git Graph).

## 10. How to continue (suggested first steps)

1. Close AutoCAD, delete `bin` and `obj`, run `build.bat`, copy the full error list.
2. Fix the errors file by file (section 7). Do not change the conventions in section 4.
3. `install.bat`, start AutoCAD, `BOLTTOOL`; test the list in section 7 ("Runtime things").
4. Commit as "v2 element stack".
5. Then pick items from section 8.
