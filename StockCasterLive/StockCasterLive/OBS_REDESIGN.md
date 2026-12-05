# EdgarCaster Live — OBS-style redesign

## Goal

Rebuild the app around a scene collection and explicit sources. Preview and stream must render the same composed frame so that source position, crop, visibility, and privacy masks cannot drift between what the operator sees and what viewers receive.

The redesign keeps the existing RTMP streaming, local recording, microphone/system-audio mixing, privacy masking, updater, and Korean-first workflow. It replaces the single-screen settings form and implicit capture decisions with a studio workspace.

## Studio workspace

```text
┌────────────────────────────────────────────────────────────────────────────────────┐
│ EdgarCaster Live   Scene Collection: 방송 프로필 ▾   [설정]       ● 대기   [방송] [녹화] │
├──────────────┬────────────────────┬────────────────────────────────┬───────────────┤
│ 장면         │ 소스               │ 미리보기                       │ 송출 제어      │
│              │                    │                                │               │
│ 기본 장면    │ 👁 차트 창         │       16:9 program canvas      │ 방송 서버      │
│ 차트+손익    │ 👁 손익 오버레이   │       scene transforms         │ 방송 시작      │
│ 대기 화면    │ 🔒 계좌정보 모자이크│       selection handles        │ 녹화 시작      │
│ [+] [-]      │ [+ 소스] [▲] [▼]   │                                │ 상태/경과 시간 │
├──────────────┴────────────────────┴────────────────────────────────┴───────────────┤
│ 오디오 믹서  마이크 [━━━━━━━] [음소거]     PC 소리 [━━━━] [음소거]     전환: 컷 ▾      │
├────────────────────────────────────────────────────────────────────────────────────┤
│ 상태 · 캡처 프레임 정상 · 녹화 위치 · 오류/경고                                      │
└────────────────────────────────────────────────────────────────────────────────────┘
```

### Docks

- **Scenes**: create, rename, duplicate, delete, reorder, and switch scenes. A scene switch is applied to preview and live output without restarting the RTMP connection.
- **Sources**: explicit source list with visibility, lock, ordering, and properties. Dragging a source in the preview edits its transform on the fixed 1920×1080 scene canvas.
- **Preview**: one compositor output, letterboxed to fit. The source crop and privacy-mask coordinates are stored in canvas coordinates, not WPF control pixels or desktop DPI coordinates.
- **Audio Mixer**: one strip per input with a real peak meter, gain, mute, and device state. Monitoring is separate from broadcast capture.
- **Controls**: connection, stream, recording, and recovery state are always visible. Advanced server and encoder settings live in a separate settings dialog.

## Source model

```text
SceneCollection
  └─ Scene
       ├─ SceneItem (source reference, order, visibility, lock, transform, crop)
       └─ SceneItem ...

SourceCollection
  ├─ WindowCaptureSource (explicit HWND selection)
  ├─ DisplayCaptureSource (explicit monitor or user-drawn desktop rectangle)
  ├─ ImageSource
  ├─ TextSource
  ├─ MicrophoneSource
  └─ SystemAudioSource
```

`Source` owns capture/device configuration. `SceneItem` owns placement and visibility. Reusing one source in two scenes therefore does not duplicate capture sessions, while each scene can place or crop it differently.

The first migration release should implement window capture, display/region capture, and the current overlay behavior. Image/text sources and studio-mode preview/program separation can follow without changing the scene file format.

## Capture and rendering rules

1. The operator chooses **Window Capture** or **Display/Region Capture** explicitly. Drawing a screen rectangle must never guess a window from its center point.
2. A capture source publishes timestamped frames plus its pixel dimensions and status. Its crop is mapped against that frame's declared bounds.
3. A single `SceneCompositor` renders the active scene to a fixed canvas. The preview displays this output and the stream encoder consumes the same output.
4. Source selection, crop, order, transform, visibility, and privacy-mask changes update the compositor. Preview-only state is not allowed.
5. If a hidden window stops rendering or produces an invalid frame, the source reports that condition. It must not silently substitute pixels from a window covering it. The UI offers a visible-screen capture source as an explicit alternative.
6. The audio mixer remains independent of video rendering. Audio inputs are named channels so scene-level mute/visibility can be added without rebuilding the FFmpeg process.

## Scene file and migration

Add a versioned scene-collection JSON document. Persist stable source identities (process/app identity and a human-readable title), never HWND values. HWNDs are resolved when the collection opens. Persist transforms and crops as normalized canvas/source values.

On first run after upgrade, migrate the existing selected window/region, masks, and overlays into one scene named `기본 장면`. Keep current server, stream-key consent, audio-device, quality, and recording-folder settings in the existing app settings file. Migration must not erase the old settings file if a source cannot be rebound.

## Implementation sequence

### Phase 1 — Safe core

- Introduce `Source`, `SceneItem`, `Scene`, and versioned `SceneCollection` models.
- Migrate the current configuration to one `기본 장면`.
- Replace center-point HWND inference with explicit capture-source selection.
- Make preview and stream consume the same compositor frames; add source-health and coordinate diagnostics.

### Phase 2 — Studio shell

- Replace the form layout with the dark dock workspace above.
- Add scene/source lists, properties, visibility/lock/order actions, and preview transform handles.
- Move server/encoder details into a settings dialog; retain persistent stream/record controls in the main window.

### Phase 3 — Live scene operations

- Switch scenes while streaming without restarting RTMP.
- Keep local recording synchronized with scene switches.
- Add cut/fade transitions and source add/remove/update notifications.

### Phase 4 — OBS-style sources and polish

- Add image/text sources, hotkeys, scene collection import/export, and studio mode.
- Add recovery messaging for unsupported/occluded hardware-accelerated windows.
- Package and test a new major version only after preview, live output, and local recording agree on the same scene.

## Acceptance criteria

- Switching scenes changes the viewer output without reconnecting to the RTMP server.
- Preview and the recorded sample show the same crop, layer order, transforms, and masks.
- A selected window is never silently replaced by the covering desktop window.
- A desktop-region source captures exactly the selected rectangle and clearly reports when another window obscures it.
- Existing settings migrate into `기본 장면` without exposing or clearing the stream key.
- Broadcast and recording controls remain usable while the source/properties docks are open.

## Current code areas to replace or split

- `MainWindow.xaml` and `MainWindow.xaml.cs`: one settings form and event-heavy state become a dock workspace plus scene/source controllers.
- `StreamingSettings.cs`: retain connection/device preferences; move scene content to a versioned scene collection.
- `VideoCompositor.cs`: become the single scene renderer with fixed canvas dimensions and mutable scene graph.
- `FfmpegStreamingService.cs`: consume compositor output and apply scene changes without restarting the streaming process; synchronize recording with the same scene graph.
- `WindowCaptureService.cs` and `OverlayWindowCapture.cs`: become explicit display/window source implementations with frame-bound metadata and clear failure states.
