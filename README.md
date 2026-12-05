# URP render graph cache: a camera's render into a texture comes out vertically mirrored

A minimal Unity project that reproduces a bug in the Universal Render Pipeline's render graph compilation cache. On
Direct3D 11, a camera that renders to the screen and is then pointed at a render texture can render into that texture
**vertically mirrored** (rows in reverse order; left and right unchanged). It happens when the frames into the texture
reuse the cached compile of the same camera's screen frames.

- Unity **6000.3.10f1**, URP **17.3.0**, Render Graph (not Compatibility Mode)
- Direct3D 11, Windows
- Reproduces in the Editor's Play Mode and in a built player (tested on an AMD Radeon 780M)

## When it happens

All three of these:

1. **The camera renders an 8-bit frame** (`Camera.allowHDR = false`, or HDR off in the URP asset). With HDR, URP
   describes the screen target with an HDR format, which no 8-bit texture matches.
2. **Another base camera renders after it.** URP adds the UI overlay passes (`Draw UIToolkit/uGUI Overlay`,
   `Draw IMGUI/SoftwareCursor Overlay`) only to the last base camera's frames, and only when it renders to the screen.
   When the camera is the last one, its screen frames have two passes its texture frames lack, so their graphs never
   match. A game with several screen cameras (a world camera, then UI or effects cameras) has this shape.
3. **The texture has the screen's size and colour format**, for example `R8G8B8A8_SRGB` from
   `RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32)` in a linear-colour project.

The frames into the texture then hash the same as the camera's screen frames, reuse their compiled graph, and come out
mirrored. Any of these keeps the texture frames from reusing it, and the picture comes out upright: a different colour
format, a different size, a half-float texture, or compilation caching switched off.

## What goes wrong

Paths are in `Library/PackageCache`, from URP 17.3.0 and its matching `com.unity.render-pipelines.core`.

1. **The render graph caches compiles by a hash** of each frame's passes and the textures they use
   (`render-pipelines.core/Runtime/RenderGraph/RenderGraph.cs`, `ComputeGraphHash`). For an *imported* texture, the hash
   covers its format, dimension, MSAA, size and clear/discard flags, **but not its UV origin**
   (`RenderGraphPass.cs`, `ComputeTextureHash`, lines 360-413).
2. **URP imports a camera's final target with a UV origin that depends on what it is.** It is top-left for the screen on
   a platform whose UVs start at the top (Direct3D), and bottom-left for a texture
   (`render-pipelines.universal/Runtime/UniversalRendererRenderGraph.cs`, `ImportBackBuffers`, lines 1711-1713:
   top-left only when `cameraData.targetTexture == null`).
3. **On a cache hit, the compile is reused without re-reading the resources.** `NativePassCompiler.Initialize` takes
   the cached context data and returns "cached", so `Compile` (whose `SetupContextData` copies each texture's UV origin
   into the compiled data) does not run (`Compiler/NativePassCompiler.cs`, lines 81-100 and 136-157). Passes read the
   origin from the compiled data (`Compiler/CompilerContextData.cs`, `GetTextureUVOrigin`, lines 253-262).
4. **The final blit flips when its source's and destination's origins differ**
   (`render-pipelines.universal/Runtime/RenderingUtils.cs`, `GetFinalBlitScaleBias`, lines 1149-1157). In a texture
   frame that reused a screen frame's compile, the destination still reads top-left, so `BlitFinalToBackBuffer` gets
   `_BlitScaleBias = (1, -1, 0, 1)` instead of `(1, 1, 0, 0)` and writes the picture into the texture with its rows
   reversed.

A GPU capture (RenderDoc) of a mirrored frame and an upright one shows every pass identical except that one constant of
the final blit.

## How to run it

The project is already set up: `Assets/Repro.unity` and the URP asset in `Assets/Settings` are ready.

### In the Editor

1. Open the project in Unity 6000.3.10f1. The graphics API is set to Direct3D 11 in the Player settings.
2. Open `Assets/Repro.unity` and press **Play**.
3. Read the lines starting `[Repro]` in the Console. Play Mode stops by itself when the run ends, about 30 seconds in.

Or from a command line, which writes the log to a file and exits the Editor when done (no `-batchmode`: it needs a
graphics device):

```
Unity.exe -projectPath <this folder> -executeMethod ReproSetup.Play -logFile repro.log
```

### As a player

```
Unity.exe -batchmode -quit -projectPath <this folder> -executeMethod ReproSetup.Build -logFile build.log
Build\Repro.exe -logFile player.log
```

The player opens a 1280x720 window, runs the trials and quits; the results are the `[Repro]` lines in `player.log`.

## What it does

`Assets/ReproRunner.cs` (on the scene's camera) does everything at run time:

1. Turns HDR off on the camera and adds a second, empty base camera that renders after it (conditions 1 and 2).
2. For each trial, lets the camera render to the screen for 30 frames, points it at a texture for two frames, reads the
   texture back, and checks the colour near the top and near the bottom. The scene has a **red quad at the top** of the
   view and a **blue quad at the bottom**, so red-on-top is `UPRIGHT` and blue-on-top is `MIRRORED`.
3. Runs the trials:
   - screen-sized textures in each 8-bit colour format (`R8G8B8A8_SRGB`, `B8G8R8A8_SRGB`, `R8G8B8A8_UNorm`,
     `B8G8R8A8_UNorm`), and one made with `GetTemporary(w, h, 24, ARGB32)`;
   - controls: twice the screen's size, a half-float texture, and every format again with compilation caching switched
     off (by reflection on `UniversalRenderPipeline.s_RenderGraph.m_EnableCompilationCaching`).
4. Logs, for each texture frame, the identity of the compiled graph it executed next to the screen frames'. The same
   number means the texture frame reused the screen frames' compile from the cache. (With caching off, every frame uses
   the render graph's one shared default object, so the numbers match without meaning anything.)

`Assets/GraphDump.cs` and `Assets/GraphDumpFeature.cs` are a diagnostic: a pass on every camera's frames that logs the
names of all the passes in the executing graph, for the first screen frame and texture frames of each kind of trial. They
show a screen frame and a texture frame of the camera have the same 14 passes. The 15-pass lines are the second, empty
camera. The repro does not need them; removing the feature from `Assets/Settings/ReproRenderer.asset` leaves the results
the same.

`Assets/Editor/ReproSetup.cs` has the command-line entry points (`Play`, `Build`) and `SetupAndBuild`, which recreates
the settings and scene from scratch.

## Expected output

The screen-matching format comes out mirrored, every time; everything else comes out upright:

```
[Repro] Unity 6000.3.10f1, Direct3D11 (AMD Radeon(TM) 780M), uvStartsAtTop True, screen 1280x720, default LDR format R8G8B8A8_SRGB, URP MSAA 1
[Repro] screen-sized, GetTemporary(w, h, 24, ARGB32) (colour R8G8B8A8_SRGB, depth D32_SFloat_S8_UInt, MSAA 1): top blue, bottom red -> MIRRORED
[Repro] screen-sized, GetTemporary(w, h, 24, ARGB32) (colour R8G8B8A8_SRGB, depth D32_SFloat_S8_UInt, MSAA 1): top blue, bottom red -> MIRRORED
[Repro] screen-sized, GetTemporary(w, h, 24, ARGB32) (colour R8G8B8A8_SRGB, depth D32_SFloat_S8_UInt, MSAA 1): top blue, bottom red -> MIRRORED
[Repro] screen-sized R8G8B8A8_SRGB (colour R8G8B8A8_SRGB, depth D32_SFloat_S8_UInt, MSAA 1): top blue, bottom red -> MIRRORED
[Repro] screen-sized R8G8B8A8_SRGB (colour R8G8B8A8_SRGB, depth D32_SFloat_S8_UInt, MSAA 1): top blue, bottom red -> MIRRORED
[Repro] screen-sized B8G8R8A8_SRGB (colour B8G8R8A8_SRGB, depth D32_SFloat_S8_UInt, MSAA 1): top red, bottom blue -> UPRIGHT
...
[Repro] 2x screen size R8G8B8A8_SRGB (control) (colour R8G8B8A8_SRGB, depth D32_SFloat_S8_UInt, MSAA 1): top red, bottom blue -> UPRIGHT
[Repro] screen-sized R16G16B16A16_SFloat (control) (colour R16G16B16A16_SFloat, depth D32_SFloat_S8_UInt, MSAA 1): top red, bottom blue -> UPRIGHT
[Repro] compilation caching switched to False
[Repro] screen-sized R8G8B8A8_SRGB, caching off (control) (colour R8G8B8A8_SRGB, depth D32_SFloat_S8_UInt, MSAA 1): top red, bottom blue -> UPRIGHT
...
[Repro] done
```

And, between them, the compiled-graph lines: the mirrored trials' texture frames used the same compiled graph as the
screen frames; the upright ones, a different one.

```
[Repro]   texture frame 1: compiled graph -625142210 (screen frames: -625142210)
```

If no trial comes out mirrored, check the first line: the screen's default LDR format must be one the 8-bit trials
cover, and the device type must be `Direct3D11` with `uvStartsAtTop True`.

## Workarounds

- Render into a texture whose description can never match the screen's, such as a half-float target, then convert it
  to 8-bit with a blit. This is what the half-float control shows.
- Switch compilation caching off (Enable Compilation Caching, in the Render Graph settings under Project Settings >
  Graphics), at a CPU cost every frame.

## Sharing this project

Share only `Assets`, `Packages`, `ProjectSettings`, `README.md` and `.gitignore`. Unity regenerates everything else
(`Library`, `Logs`, `Temp`, `UserSettings`, `Build`) when the project opens, and those folders hold machine- and
user-specific data, such as the Editor layout Unity copies from the user's preferences into `UserSettings`.
