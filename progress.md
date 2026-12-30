# MorpheusHypno - Progress Notes

Last updated: 2026-09-02

## Session 2026-08-05: Editor/Player mode + MainPage UI

### 1. HTML rendering in sequence summary

- Added `MPHEditor/Converters/HtmlToFormattedStringConverter.cs`: parses simple HTML
  (via HtmlAgilityPack) into a `FormattedString` (bold/italic/br/p supported).
- Wired into `MainPage.xaml` (`DisplaySummary` label uses `FormattedText` + this converter).

### 2. RealtimeEditorPage scroll fix

- `RealtimeEditorPage.xaml`: wrapped the 5-oscillator `StepEditor` in a `ScrollView`
  (Play/Stop buttons stay fixed at top). Confirmed working on a Tab S6 Lite (10.4",
  1200x2000) where oscillator 5 was previously clipped with no way to reach it.

### 3. Editor vs Player mode mechanism (single project, no code duplication)

Decision history (see chat for full reasoning):

- Rejected: two separate .csproj (too much duplication risk).
- Rejected: platform-based flag (Windows=Editor, Android=Player) - too rigid.
- CHOSEN: dynamic window-width threshold (600 dp). Single source of truth:
  `MPHEditor/Services/EditorModeService.cs` (`IEditorModeService`), registered as a
  singleton in `MauiProgram.cs`.
  - `App.xaml.cs`: subscribes to `Window.SizeChanged`, calls
    `_editorModeService.UpdateFromWindowWidth(window.Width)` (also once at startup).
  - `AppShell.xaml.cs`: subscribes to the service's `PropertyChanged` to show/hide the
    "Realtime Editor" `FlyoutItem` (`x:Name="RealtimeEditorFlyoutItem"`, default
    `IsVisible="False"` in XAML to avoid a flash before first resize event).
  - `MainViewModel.cs`: injects `IEditorModeService`, exposes `[ObservableProperty] bool
    IsEditorMode`, synced via the service's `PropertyChanged` (marshalled onto
    `MainThread`).
- Known Android limitation (documented, NOT fixed - low priority since Android is
  Player-only for now): `RotaryButton` (`MPHEditor/Controls/RotaryButton.cs`) uses a
  `PanGestureRecognizer` on a `GraphicsView`; nested inside `ScrollView`s (horizontal in
  `OscillatorEditor.cs`, vertical in `RealtimeEditorPage.xaml`), Android's ScrollView
  touch interception breaks drag-to-change-value (tap-to-enter-value still works).
  Would need platform-specific `requestDisallowInterceptTouchEvent` if Android editor
  support becomes a priority again.

### 4. MainPage.xaml UI changes (editor-only affordances)

- Collection row: `Add`/`Delete` buttons added, `IsVisible="{Binding IsEditorMode}"`,
  bound to `AddProgramCommand`/`DeleteProgramCommand` (stubs) in `MainViewModel`.
- Per-sequence expanded row: 3 `ImageButton`s (plus.png / edit.png / play.png) bound to
  `PlaylistCommand` / `GoToEditCommand` / `GoToPlayCommand` (stubs, take `MPHSequence`
  parameter). `edit.png` button also has `IsVisible` bound to `IsEditorMode`.
  - IMPORTANT XAML pattern used: the `CollectionView.ItemTemplate`'s `DataTemplate` has
    `x:DataType="models:MPHSequence"`, so bindings to `MainViewModel` properties/commands
    from inside it must use:
    `{Binding Source={x:Reference SequenceList}, Path=BindingContext.XXX, x:DataType=vm:MainViewModel}`
    (`SequenceList` is the `x:Name` of the `CollectionView`).
- Bottom row: replaced the `BleStatusMessage` label with a sequence counter
  (`{Binding Sequences.Count, StringFormat='{0} Sequences'}`), added `Add`/`Delete`
  buttons (editor-only) bound to `AddSequenceCommand`/`DeleteSequenceCommand` (stubs).
  BLE icon + `ActivityIndicator` kept, moved to the last grid column.
  NOTE: `Sequences.Count` binding only refreshes when `Sequences` is reassigned wholesale
  (as done in `OnSelectedCollectionChanged`), not on in-place Add/Remove - keep this in
  mind once `AddSequenceCommand`/`DeleteSequenceCommand` are actually implemented.

## All RelayCommand stubs added to MainViewModel.cs (empty, TODO comments)

- `AddProgramCommand` / `DeleteProgramCommand` (collection add/delete)
- `AddSequenceCommand` / `DeleteSequenceCommand` (sequence add/delete)
- `PlaylistCommand(MPHSequence)` / `GoToEditCommand(MPHSequence)` / `GoToPlayCommand(MPHSequence)`

## Pending / next steps (not started)

- Implement the actual logic behind all the stub commands above.
- Decide on real navigation target/mechanism for `GoToEditCommand` (presumably a future
  `EditorPage`, not yet created) and `GoToPlayCommand`.
- Consider extracting shared UI (MainPage/MainViewModel/converters) into a separate MAUI
  class library (e.g. `MPHUI`) IF/WHEN a real `MPHPlayer` project is started - explicitly
  deferred for now per user decision (avoid premature generalization).
- Revisit Android RotaryButton drag bug if/when editor mode needs to work on Android.

Build status: solution builds successfully (`dotnet build MorpheusHypno.sln`) as of the
last change in this session.

## Session 2026-08-06: PlayerPage adapted from old Morpheus project

Copied `PlayerPage.xaml`, `PlayerPage.xaml.cs`, `PlayerViewModel.cs` from the old Morpheus
project and adapted them in place (kept the same file names/locations):

- `MPHEditor/ViewModels/PlayerViewModel.cs`: renamed namespaces (`MPEditor.ViewModel` ->
  `MPHEditor.ViewModels`), `DmSequence` -> `MPHSequence`, `BaseViewModel` -> `ObservableObject`.
  Removed Category/Level display, language picker/`ILanguageService`/`CustomPickerPopup`
  dependency, and the `DmDSP`-based "Frequencies" clock readout entirely (none of that
  infra exists in this project). Aligned with the existing `ISequencePlayerService` API
  (`SetPlayerAsync`, `PausePlayerAsync` instead of the old sync `SetPlayer`/`PausePlayer`).
  Uses `IMPHElementService.LoadSequenceAsync` to lazily load full `Sequence` content
  on `[QueryProperty(nameof(MphSequence), "MPHSequence")]` change. Rating persists via
  `Userdata.SaveJsonFileAsync` (already existed on `JsonBase`).
  IMPORTANT FIX vs old code: `ISequencePlayerService` is a shared singleton in this project
  (unlike the old project) - removed the erroneous `_sequencePlayerService.Dispose()` call
  in `PlayerPage.xaml.cs`'s `OnDisappearing` (would have broken the service for the whole app).
- `MPHEditor/ViewModels/MainViewModel.cs`: added `PlaylistMode` stub property (used by
  `PlayerViewModel.SequenceEnded` for loop-vs-advance-to-next-playlist-item logic).
  `GoToPlayCommand` now navigates via `Shell.Current.GoToAsync(nameof(PlayerPage), ...)`
  passing the `MPHSequence` as a query parameter.
- `MPHEditor/AppShell.xaml.cs`: registered `PlayerPage` route via `Routing.RegisterRoute`
  (not a flyout item - reached only via `GoToPlayCommand` with a sequence parameter).
- New converters created (none of these existed, and none of the old project's XAML
  styles like `GradientPageStyle`/`DescriptionTitleLabel`/`IconImage`/`HtmlDetailLabel`
  existed either - replaced with plain inline properties):
  - `MPHEditor/Converters/PlayImageConverter.cs` (PlayerStateEnum -> play/pause icon)
  - `MPHEditor/Converters/RatingToStarsConverter.cs` (int 0-5 -> row of star images)
  - `MPHEditor/Converters/StringToBoolConverter.cs`, `NullToBoolConverter.cs` (visibility
    helpers for the optional Author/Version/CreatedAt metadata row - these DO exist on
    `MPHCore.Models.Sequence`, so that row was kept, just needed local converters)
- DI registration added in `MauiProgram.cs` for `PlayerViewModel`/`PlayerPage` (singleton,
  consistent with `RealtimeEditorPage` pattern).

Build status: solution builds successfully after this adaptation.

Deferred/not implemented in this pass:

- `MainPage.NeedsRefresh` static-flag refresh mechanism from the old project was dropped -
  not needed since `MPHSequence`/`Userdata` are shared references between `MainViewModel`'s
  `Sequences` collection and the `PlayerViewModel`, so rating changes are reflected in the
  same objects automatically (no explicit list refresh required with current UI).
- Tested on a real Android device (2026-08-06): PlayerPage navigation, BLE brightness,
  play/pause/stop, audio playback, slider drag seek, and rating persistence/display all work.
  Remaining: loop/playlist-advance behavior and any final polish.

## Player mode functional milestone (2026-08-06)

The player mode can be considered fully functional after end-to-end validation on Android:

- Editor-only controls are correctly hidden in player mode (no Realtime Editor flyout, no edit button).
- MainPage -> PlayerPage navigation passes the selected `MPHSequence` and loads it.
- BLE connection, sequence upload, playback, and audio are working.
- Brightness slider is debounced to avoid BLE flooding.
- User rating is displayed on MainPage and updated from PlayerPage.

Build status: solution builds successfully and has been validated on device.

## Session 2026-08-06 (suite): RealtimeEditor auto-play fix + Copy/Paste plan

### Termine

- Correction du passage auto en mode Play quand on modifie un parametre d'oscillateur en Stop.
  - Fichier: `MPHEditor/ViewModels/RealtimeEditorViewModel.cs`.
  - Ajout propriete `IsPlaying` (true apres `PlayAsync`, false apres `StopAsync`).
  - `UpdateStepAsync` ne fait plus rien (pas d'envoi BLE UPDATE_STEP) si `IsPlaying == false`.
  - Build valide.

### En cours / a faire prochaine session : Copy/Paste Modulateur & Oscillateur

Objectif demande par l'utilisateur:

1. Copy/Paste d'un modulateur (Freq, Bright ou Duty) vers un modulateur du MEME role
   dans un autre oscillateur (ex: Duty -> Duty uniquement).
2. Copy/Paste d'un oscillateur complet (waveform, phase, + les 3 modulateurs) vers un
   autre oscillateur.
3. Feedback visuel indiquant quel element est actuellement "copie" (bordure en surbrillance).

Plan valide avec l'utilisateur (voir conversation Cascade pour details complets):

1. Ajouter des methodes de mutation en place dans `MPHCore/Models/SequenceContent.cs`:
   - `Modulator.CopyFrom(Modulator source)` -> copie tous les champs (Mode, Value, Start,
     End, LfoWaveform, LfoFrequency, Low, High)
   - `Oscillator.CopyFrom(Oscillator source)` -> copie Waveform, PhaseDegrees, puis delegue
     aux 3 `Modulator.CopyFrom` (Frequency, Brightness, Duty)
     IMPORTANT: ne PAS remplacer la reference de l'objet (Modulator/Oscillator ne sont pas
     `INotifyPropertyChanged`), toujours muter en place puis appeler `RebuildEditor()` +
     declencher l'evenement Changed manuellement (meme pattern que le reste du code existant).

2. Nouveau clipboard en memoire (nouvelle petite classe, ex:
   `MPHEditor/Services/EditorClipboard.cs` ou statique dans Controls):
   - Stocke soit un `Modulator` clone + son "role" (Title: "Freq"/"Bright"/"Duty") pour
     valider que paste ne se fait qu'entre memes roles,
   - soit un `Oscillator` clone pour le clipboard "oscillateur complet".
   - Ces deux clipboards sont independants (on peut avoir copie un modulateur ET un
     oscillateur en meme temps sans conflit).
   - Doit exposer un evenement/notification (ou etre observable) pour rafraichir le
     highlight visuel sur tous les editeurs ouverts quand le contenu change.

3. `ModulatorEditor.cs` (`MPHEditor/Controls/`):
   - Ajouter boutons Copy/Paste (icones) pres du titre (`_titleLabel`) ou menu contextuel.
   - Copy: stocke `Modulator.Clone()` + Title dans le clipboard modulateur.
   - Paste: actif seulement si `clipboard.Role == this.Title`. Utilise `Modulator.CopyFrom`,
     puis `RebuildEditor()` + `OnModulatorChanged()`.
   - Feedback visuel: le `Border` externe change de couleur de bordure (ex orange) quand ce
     modulateur EST la source actuellement copiee ; revient a la normale si un autre
     element devient la source.

4. `OscillatorEditor.cs` (`MPHEditor/Controls/`):
   - Meme principe au niveau oscillateur (boutons dans `leftColumn` pres du titre).
   - Copy: `Oscillator.Clone()` dans le clipboard oscillateur.
   - Paste: `Oscillator.CopyFrom(source)`, `RebuildEditor()`, `OnOscillatorChanged()`.
   - Meme feedback visuel sur la `Border` externe du controle.

5. Verification:
   - Confirmer que le paste declenche bien `StepChangedCommand`/`UpdateStepCommand` comme
     un changement normal (donc respecte la logique `IsPlaying` ajoutee cette session:
     si Stop, pas d'envoi BLE; si Play, envoi BLE apres paste).
   - Tester visuellement l'apparition/disparition du highlight de copie.

## Session 2026-08-07: Copy/Paste, Load/Save Step, debounce fix

### Termine

1. **Copy/Paste modulateur et oscillateur** (UX icones pres du titre):
   - `MPHCore/Models/SequenceContent.cs`: ajout `Modulator.CopyFrom` et `Oscillator.CopyFrom`.
   - `MPHEditor/Controls/EditorClipboard.cs`: presse-papiers statique en memoire (modulateur + role, oscillateur complet), avec evenement `Changed`.
   - `MPHEditor/Controls/ModulatorEditor.cs`: icones `copy.png`/`paste.png` apres le titre, paste restreint au meme role (Freq -> Freq, Bright -> Bright, Duty -> Duty), bordure orange sur la source copiee.
   - `MPHEditor/Controls/OscillatorEditor.cs`: meme chose pour les oscillateurs, plus `RefreshFromModel()` et forçage du rafraîchissement des 3 modulateurs enfants apres un paste (car les `Modulator` sont mutés en place).

2. **Load/Save Step**:
   - `MPHEditor/Utilities/AppDirectories.cs`: ajout `GetStepsDirectory()` (`<AppData>/Steps`).
   - `MPHEditor/ViewModels/RealtimeEditorViewModel.cs`: `SaveStepCommand` (saisie nom via `DisplayPromptAsync`, overwrite avec confirmation) et `LoadStepCommand` (liste via `DisplayActionSheetAsync`).
   - `MPHEditor/Pages/RealtimeEditorPage.xaml`: boutons "Load Step" / "Save Step" apres le label de brightness.
   - Les fichiers `.json` sont lus/ecrits avec `JsonBase.LoadJsonFileAsync<Step>` / `Step.SaveJsonFileAsync`.

3. **Suppression du bruit `TaskCanceledException` lors du drag**:
   - Remplacement du debounce par `CancellationTokenSource` (produisait beaucoup d'exceptions annulees bruyantes dans le debugger) par un mecanisme "derniere requete gagne" a base de `int` incrementes (`_updateRequestId`, `_brightnessRequestId`) dans `UpdateStepAsync` et `DebouncedSendBrightnessAsync`.
   - Plus d'exception levee pour annuler un debounce, tout en gardant un delai de 200 ms.

### Remarques / notes

- Le paste du modulateur s'effectue sur un **clone fige au moment du copy** (comportement presse-papier classique), pas sur les valeurs actuelles si la source a ete modifiee entre-temps.
- Future amelioration discutee: commande de suppression de steps sauvegardes (deferred).
- Build valide pour les deux cibles (`net10.0-android` et `net10.0-windows10.0.19041.0`).

## Session 2026-08-07 (suite): Ajustements RealtimeEditor

### Termine

1. **Fix Play/Stop**:
   - `MPHEditor/ViewModels/RealtimeEditorViewModel.cs`: dans `PlayAsync`, envoi explicite de `CurrentStep` et du brightness global **avant** la commande `PLAY`, pour que le firmware demarre depuis la step actuellement affichee (les modifications faites en mode Stop n'etaient pas prises en compte au Play).

2. **Ajustements de layout RealtimeEditor**:
   - `MPHEditor/Controls/OscillatorEditor.cs`: `WidthRequest = 290` sur `_frequencyEditor`, `_brightnessEditor`, `_dutyEditor` (taille max en mode LFO), `WidthRequest = 1050` sur le `Border`.
   - `MPHEditor/Pages/RealtimeEditorPage.xaml`: alignement du `StepEditor` sur la gauche de la fenetre en l'entourant d'un `HorizontalStackLayout` dans le `ScrollView`.

### Prochain gros travail

- Page d'edition (sequence editor / step editor avance) - a planifier en prochaine session.

## Session 2026-08-08: EditPage refinements and functionality

### Completed

1. **Editable step duration (`CurrentStepDurationText`)**:
   - Changed `CurrentStepDuration` (TimeSpan, read-only) to `CurrentStepDurationText` (string, TwoWay).
   - `ConfirmStepDurationChange(string?)`: parses user input as seconds (`130`) or `mm:ss` (`02:10`), validates, updates `CurrentStep.DurationSeconds`, refreshes `SequenceDurationFormatted` and `CurrentStepPositionFormatted`, sets `IsModified = true`.
   - Triggered by both `Completed` (Enter) and `Unfocused` (focus lost) events on the Entry.

2. **Step position display format**:
   - `CurrentStepPositionFormatted` now shows `start - end` (e.g., `00:10 - 00:30`).

3. **LoadStep command**:
   - Reused same logic as `RealtimeEditorViewModel.LoadStepAsync`: lists saved `.json` steps from `AppDirectories.GetStepsDirectory()`, displays `ActionSheet`, loads selected step into current step index.
   - Preserves the current step's duration (only oscillator parameters are replaced).

4. **Sound icon and audio duration**:
   - Added `SoundIcon` property (returns `sound.png` or `nosound.png` based on `MphSequence.HasAudio`).
   - Added `SoundDurationFormatted` property (displays audio duration as `mm:ss` or `--:--`).
   - Added `AudioDuration` property to `ISequencePlayerService` / `SequencePlayerService` (reads from `_audioPlayer.Duration`).
   - `OnMphSequenceChangedAsync` calls `SetPlayerAsync` at load time to initialize audio info.

5. **Play/Pause button fixes**:
   - **Missing icon**: `EditPage.xaml` was missing the `PlayImageConverter` resource declaration. Added `xmlns:converters` and `ResourceDictionary` with `PlayImageConverter`.
   - **Pause not working**: `StartPlayerAsync` awaits `ContinueTimerAsync()` which loops for the entire playback. Default `[RelayCommand]` on async Task disables the command during execution. Fixed with `[RelayCommand(AllowConcurrentExecutions = true)]`.

6. **UI tweaks made by user**:
   - Rounded border radius reduced to 5 on all Border elements.
   - Added buttons: LoadStep, CutStep, MoveBorder (stubs).
   - Moved BLE toggle icon to player row.
   - Added brightness value label next to slider.
   - Added columns for audio icon/duration in player row.

### Stub commands added (to implement later)

- `CutStep()` - cut step at cursor position
- `MoveBorder()` - move border between current and next step
- `RandomizeStep()` - randomize step parameters
- `SetRandomProperties()` - set randomization properties

### Build status

Solution builds successfully for both targets (`net10.0-android` and `net10.0-windows10.0.19041.0`).

### Remaining work (see todo.md)

- Waveform with overlaid timeline (import from Morpheus)
- CutStep, MoveBorder, RandomizeStep, RandomizeProperties implementations
- Edit Metadata (consider simplifying bilingual metadata to single-language)

## Session 2026-08-09: Copy/Paste clipboard refinement and Cut/Move/Window size

### Completed

1. **Copy/Paste deselect-on-change behavior**:
   - `MPHEditor/Controls/EditorClipboard.cs`: added `ClearModulator()` and `ClearOscillator()` methods.
   - `MPHEditor/Controls/ModulatorEditor.cs`: `OnModulatorChanged()` clears the modulator clipboard when the copied source is modified, resetting the orange border highlight.
   - `MPHEditor/Controls/OscillatorEditor.cs`: `OnOscillatorChanged()` clears the oscillator clipboard when the copied source is modified, resetting the orange border highlight.

2. **Paste button disabled when clipboard is empty**:
   - `ModulatorEditor.RefreshHighlight()` now sets `_pasteButton.IsEnabled` only when a compatible modulator is in the clipboard.
   - `OscillatorEditor.RefreshHighlight()` now sets `_pasteButton.IsEnabled` only when a copied oscillator exists.

3. **Independent modulator clipboards per role**:
   - `EditorClipboard.cs` now stores copied modulators in per-role dictionaries (`Freq`, `Bright`, `Duty`).
   - `ModulatorEditor.cs` uses role-specific `GetCopiedModulator(Title)` / `GetCopiedModulatorSource(Title)` / `ClearModulator(Title)`, so copying one role no longer invalidates another.

4. **EditPage time precision**:
   - `EditViewModel.TryParseTimeString()` now accepts fractional seconds (`1:23.5` or `83.5`).
   - All time formatted properties (`SequenceDurationFormatted`, `CurrentStepDurationText`, `CurrentStepPositionFormatted`, `CurrentPositionFormatted`) now display one decimal place (`mm:ss.f`).

5. **CutStep and MoveBorder commands**:
   - `EditViewModel.CutStepAsync()` prompts for a cut position, validates boundaries, splits the current step into two.
   - `EditViewModel.MoveBorderAsync()` prompts for a new border position between current and next step, enforces a 1-second minimum on both sides.

6. **Fixed Windows window size**:
   - `MPHEditor/App.xaml.cs`: sets fixed `Width`/`Height` (1100x850) plus matching `MinimumWidth`/`MaximumWidth`/`MinimumHeight`/`MaximumHeight` on the main window for the Windows target.

### Build status

Solution builds successfully for both targets (`net10.0-android` and `net10.0-windows10.0.19041.0`).

## Session 2026-08-10: EditPage lifecycle improvements

### Completed

1. **EditPage lifecycle hooks** (`MPHEditor/Pages/EditPage.xaml.cs`):
   - `OnAppearing` now sends `SetModeAsync(BleMode.Editor)` so the firmware switches to editor mode when entering the page.
   - `OnDisappearing` now calls `StopPlayerAsync()` before the save/discard prompt, ensuring audio and LEDs stop as soon as the user leaves the page.
   - Fixed `ILogger<PlayerPage>` in `EditPage` constructor to `ILogger<EditPage>`.
   - Fixed log messages that incorrectly referenced "PlayerPage" / "player mode" to say "EditPage" / "editor mode".

2. **Step navigation moves the playback cursor** (`MPHEditor/ViewModels/EditViewModel.cs`):
   - `FirstStep`, `PreviousStep`, `NextStep`, and `LastStep` now call `SetCurrentStepIndex(..., moveCursor: true)`.
   - `SetCurrentStepIndex` optionally sets `CurrentPosition` to the start time of the newly selected step and calls `_sequencePlayerService.SeekToPositionAsync` so the timeline/audio cursor follows the step change.
   - Position-driven step updates (playback/drag) still use the default `moveCursor: false` to avoid snapping the cursor.

3. **Play from stopped pushes latest step edits to the device** (`MPHEditor/ViewModels/EditViewModel.cs`):
   - `PlayPausePlayerAsync` now sends `UpdateStepAsync` for the current step and `SendBrightnessAsync` before calling `StartPlayerAsync` when starting from the stopped state.
   - This ensures edits made while stopped are reflected on the device instead of playing the previously loaded values.

4. **LFO Low/High crash fix** (`MPHCore/Utilities/CompactSequenceEncoder.cs` and `MPHEditor/Controls/ModulatorEditor.cs`):
   - `CompactSequenceEncoder.WriteLevelModulator` now treats LFO `Low`/`High` as unordered bounds and swaps them when `Low > High`, instead of throwing `InvalidOperationException`.
   - The visible LFO rotary labels in `ModulatorEditor.BuildLfoEditor` are now both "Limit", reflecting that the two values are simply the bounds between which the LFO oscillates.
   - Fixes the crash observed when loading a sequence whose LFO modulator had the lower bound greater than the upper bound.

5. **Add Sequence command** (`MPHEditor/ViewModels/MainViewModel.cs`):
   - `AddSequence` now prompts the user for a name, creates a unique safe folder under the selected collection, builds a default 1-second `Sequence` with 5 default oscillators, creates the `SequenceMetadata`, wraps it in an `MPHSequence`, and saves `metadata.json` and `sequence.json` via `IMPHElementService`.
   - The new sequence is added to the collection, the UI list is refreshed, and the editor is navigated to with the new `MPHSequence`.

6. **StringNormalizer keeps spaces in folder names** (`MPHCore/Utilities/StringNormalizer.cs`):
   - `NormalizeString` now keeps spaces and only replaces other non-alphanumeric characters with underscores.
   - Leading and trailing spaces (and underscores) are trimmed, including after truncation in `ToSafeFolderName`, to avoid invalid folder names on Windows.

7. **Delete Sequence command** (`MPHEditor/ViewModels/MainViewModel.cs`):
   - `DeleteSequence` now confirms with the user, removes the selected `MPHSequence` from the collection and UI, deletes the sequence directory recursively, and notifies on success or failure.

8. **Add and Delete collection commands** (`MPHEditor/ViewModels/MainViewModel.cs` and `MPHCore/Services/MPHElementService.cs`):
   - `AddCollection` prompts for a collection name, creates the safe folder under the `collections` root, creates an empty `MPHCollection`, adds it to the root and UI lists (sorted), and selects it.
   - `DeleteCollection` confirms, removes the selected `MPHCollection` from the root and UI, deletes the directory recursively, and selects the next collection.
   - `MPHElementService.LoadCollectionsAsync` now loads every `collections` subdirectory, even if it contains no sequences, so that empty newly created collections persist across reloads.

9. **Add Audio command** (`MPHEditor/ViewModels/EditViewModel.cs`):
   - `AddAudio` opens a cross-platform file picker filtered to `.mp3`, confirms the selected file, copies it into the sequence directory as `sound.mp3`, then calls `SetPlayerAsync` and refreshes the waveform peaks.

### Stub commands added (to implement later)

- `CutStep()` - cut step at cursor position
- `MoveBorder()` - move border between current and next step
- `RandomizeStep()` - randomize step parameters
- `SetRandomProperties()` - set randomization properties

### Build status

Solution builds successfully for both targets (`net10.0-android` and `net10.0-windows10.0.19041.0`).

### Remaining work (see todo.md)

- Waveform with overlaid timeline (import from Morpheus)
- CutStep, MoveBorder, RandomizeStep, RandomizeProperties implementations
- Edit Metadata (consider simplifying bilingual metadata to single-language)

## Session 2026-08-23: Wi-Fi transport for the firmware (steps 1-3 of the Wi-Fi design)

Design reference: `doc/wifi_protocol.md` and `doc/ble_protocol.md` (Wi-Fi Status
Notification section). Goal: add a Wi-Fi TCP command transport alongside BLE, reusing
the same opcode dispatch, so the app can eventually use Wi-Fi for large/frequent
transfers while keeping BLE for provisioning and fallback.

### Step 1: extracted shared command dispatch

- New component `Firmware/components/command_dispatch/` (`command_dispatch.h/.c`):
  `command_dispatch_process(reply_ctx, reply_fn, data, len)` now contains all opcode
  handling (`PLAY`/`PAUSE`/`STOP`/`SEEK`/`BRIGHTNESS`/`SET_MODE`/`LOAD_*`/`UPDATE_STEP_*`),
  previously inline in `ble.c`. `ble.c` was refactored to call this function from its
  GATT write handler (`mhl_access_cb`), passing the NimBLE connection handle as
  `reply_ctx` and `mhl_reply_cb` (BLE notify) as the reply callback. This makes the
  transport (BLE vs TCP) fully decoupled from opcode logic.
- Build note: after this refactor, `idf.py build` hung for 2+ hours with 100%+ CPU and a
  runaway `ccache.exe`/xtensa-esp-elf-gcc memory footprint (~170 MB per ccache process,
  seen in Process Explorer). Root cause suspected: a corrupted `build/` directory
  (stale Ninja dependency graph) from earlier interrupted (Ctrl+C) build attempts.
  **Fix: delete the `build/` directory and rebuild from scratch** - resolved, full
  rebuild then took under 4 minutes with normal (~26%) CPU usage. Keep this in mind if
  a build ever becomes abnormally slow after an interrupted build.

### Step 2: Wi-Fi provisioning opcodes + wifi_manager component

- New component `Firmware/components/wifi_manager/` (`wifi_manager.h/.c`): owns the
  ESP-IDF Wi-Fi STA driver lifecycle. Credentials are persisted via `esp_wifi`'s native
  flash storage (`wifi_config_t` + `WIFI_STORAGE_FLASH`, no manual NVS handling needed).
  Auto-reconnects at boot if credentials are already stored. Exposes
  `wifi_mgr_state_t` (`DISCONNECTED`/`CONNECTING`/`CONNECTED`/`FAILED`) and a status
  struct (state, IPv4, TCP port), broadcast to multiple registered callbacks via
  `wifi_manager_add_state_callback()` (up to `WIFI_MGR_MAX_STATE_CALLBACKS` = 4
  subscribers; needed because both `ble.c` and `command_tcp.c` subscribe independently).
- `command_dispatch.c`: added opcodes `0x30`-`0x33` (`WIFI_SET_CREDENTIALS`,
  `WIFI_CONNECT`, `WIFI_DISCONNECT`, `WIFI_GET_STATUS`). `WIFI_GET_STATUS` returns an
  8-byte payload (op marker `0x33`, state, 4 IP octets, 2-byte LE port) instead of the
  usual 2-byte status.
- `ble.c`: tracks the active NimBLE `conn_handle` (`s_conn_handle`, set/cleared on
  GAP connect/disconnect events) so `mhl_on_wifi_state_changed()` can push unsolicited
  8-byte Wi-Fi status notifications to the connected central whenever the state changes
  (not just in reply to `WIFI_GET_STATUS`).
- Doc fix: `doc/ble_protocol.md` had a copy-paste bug (status byte 0 documented as
  `0x32` instead of `0x33`, the actual `WIFI_GET_STATUS` opcode) - corrected.
- Doc resolved: `doc/wifi_protocol.md`'s "exact TCP port" open point resolved to
  **3333** (`WIFI_COMMAND_PORT` in `Firmware/main/main.c`).
- `main.c`: calls `wifi_manager_init(WIFI_COMMAND_PORT)` before `ble_init()`.

### Step 3: TCP command server

- New component `Firmware/components/command_tcp/` (`command_tcp.h/.c`): a FreeRTOS
  task listens on the Wi-Fi command port, accepts one client connection at a time, and
  serves it with the framing described in `wifi_protocol.md` (2-byte little-endian
  length prefix, both directions). Reuses `command_dispatch_process()` directly - no
  opcode logic duplicated. `command_tcp_init()` just registers a wifi_manager state
  callback that starts the server on `CONNECTED` and stops it otherwise.
- `main.c`: calls `command_tcp_init()` right after `wifi_manager_init()`.
- Max framed message size: `COMMAND_TCP_MAX_MSG_LEN` = 4096 bytes (larger than the BLE
  ATT MTU, per the design goal of bigger `LOAD_CHUNK`/`UPDATE_STEP_CHUNK` payloads over
  Wi-Fi; still opcode-chunked, not a single-shot whole-sequence transfer).

### End-to-end hardware validation (2026-08-23)

Full manual test performed on real ESP32-S3 hardware using nRF Connect (BLE) + a Python
one-liner (TCP). Steps and results documented in `doc/test_nrf_connect.md`:

1. `WIFI_SET_CREDENTIALS` (`0x30`) sent via BLE with real SSID/password -> `30 00`
   (success) notification received.
2. Device connected to Wi-Fi (`MontryResidents`), logs confirmed
   `wifi_manager: connected, ip=192.168.1.110` and `command_tcp: listening on port 3333`.
3. Unsolicited BLE status notification received: `33 02 C0 A8 01 6E 05 0D` - correctly
   decodes to state=CONNECTED, IP 192.168.1.110, port 3333.
4. Raw TCP `PLAY` (`0x01`) command sent from a PC on the same network
   (`python -c "...socket.create_connection(('192.168.1.110',3333),5)..."`) -> reply
   `02000100` (length=2, op=0x01, result=0x00 success), device started playing.

**Firmware-side Wi-Fi transport (steps 1-3) is now validated end-to-end.**

### Not done yet (firmware side)

- No automated/scripted test suite for the Wi-Fi transport (only manual nRF Connect +
  one-off Python test so far).
- No TCP authentication/token (open point, noted as a pre-shipping concern in
  `doc/communication_protocol.md`).
- No custom Wi-Fi reconnect backoff policy (relies on ESP-IDF's built-in driver
  behavior).
- NVS/partition table flash-size mismatch noticed in boot logs (chip has 16 MB flash,
  binary image header declares 2 MB) - not investigated, not blocking current tests.

### Session 2026-08-24: MPHEditor (app) side Wi-Fi transport (step 4)

Goal: TCP counterpart to the BLE command channel, with automatic transport selection and
fallback, per the design in `doc/communication_protocol.md` (App-Side Transport Selection).

- `MorpheusHypno/MPHEditor/Services/WifiStatus.cs`: `WifiState` enum and `WifiStatus` record
  (state, IPv4, port), decoded from the 8-byte Wi-Fi status payload.
- `MorpheusHypno/MPHEditor/Services/IWifiCommandService.cs` /
  `WifiCommandService.cs`: TCP counterpart of the BLE command channel. Single persistent
  `TcpClient` connection, 2-byte little-endian length-prefixed framing (both directions),
  serialized request/response via a semaphore (`SendCommandAsync`), `TryConnectAsync` with a
  connect timeout, `WifiTransferChunkSize` = 2048 bytes for chunked transfers. Does not
  implement Wi-Fi provisioning opcodes (`0x30`-`0x33`) - those always stay on BLE by design.
- `IBleService`/`BleService`: added `WifiStatusChanged` event and
  `SetWifiCredentialsAsync`/`ConnectWifiAsync`/`DisconnectWifiAsync`/`GetWifiStatusAsync`
  (opcodes `0x30`-`0x33`), always routed over BLE via a dedicated
  `SendBleCommandAndAwaitStatusAsync` (renamed from the original BLE-only method).
  `OnStatusCharacteristicUpdated` now distinguishes the 8-byte Wi-Fi status payload from the
  regular 2-byte command status. On a `Connected` Wi-Fi status, `BleService` automatically
  tries `WifiCommandService.TryConnectAsync` (2 s timeout); on success, `_useWifiTransport`
  is set and all subsequent commands (`PlayAsync`, `SendChunkedTransferAsync`, etc.) route
  through the new `SendRawCommandAsync`/`SendCommandAndAwaitStatusAsync` wrappers, which fall
  back to BLE transparently on any Wi-Fi send failure.
- `MainViewModel`/`MainPage.xaml`: added a Wi-Fi status indicator (text glyph, no new image
  asset) next to the BLE icon. Tapping it prompts for SSID/password when disconnected/failed,
  or confirms disconnection when connected. On BLE (re)connect, `GetWifiStatusAsync` is
  called immediately to reflect a Wi-Fi connection that may have already been (re)established
  in the background (Scenario B), instead of waiting for a notification that may never come.
- `Platforms/Android/AndroidManifest.xml`: added the missing `INTERNET` permission, required
  for the raw TCP socket used by `WifiCommandService`.
- Build validated for both `net10.0-windows10.0.19041.0` and `net10.0-android` (0 errors).

### Session 2026-08-24 (later): real-device Android testing + UI fixes

Tested end-to-end on real Android hardware (BLE + Wi-Fi transport). Windows test had already
passed. Two issues found and fixed:

1. **Wi-Fi icon showed "connected" even while actually falling back to BLE.** Root cause: the
   icon was bound to `CurrentWifiState` (the *device's own* Wi-Fi status from
   `WIFI_GET_STATUS`/notifications), not to whether the app's TCP transport was actually
   active. E.g. phone Wi-Fi disabled -> device stays `Connected` to its AP, but the app's
   `WifiCommandService.TryConnectAsync` times out and falls back to BLE - icon still showed
   "on". Fix:
   - `IBleService`/`BleService`: added `IsWifiTransportActive` property and
     `WifiTransportActiveChanged` event, raised via a new `SetWifiTransportActive(bool)`
     helper that replaced all direct `_useWifiTransport = ...` assignments.
   - `MainViewModel`: `WifiIcon` now binds to `IsWifiTransportActive` instead of
     `CurrentWifiState`; `WifiStatusMessage` distinguishes "Wi-Fi: ip:port" (actually used)
     from "device connected but unreachable from this phone - using BLE".
   - Confirmed working on device: log shows both
     `WifiCommandService: Wi-Fi command connection established` and
     `BleService: Wi-Fi command transport activated` when phone Wi-Fi is on.
2. **After an explicit Wi-Fi disconnect (icon tap -> Disconnect), re-tapping the icon always
   forced re-entering SSID/password, and canceling that prompt left Wi-Fi permanently off**
   even after fully restarting the app. This matches documented firmware behavior
   (`doc/communication_protocol.md`, Scenario E): `WIFI_DISCONNECT` (`0x32`) calls
   `esp_wifi_disconnect()` but does **not** erase stored credentials, and auto-reconnect only
   ever happens once, right after an ESP32 *boot* (`WIFI_EVENT_STA_START`) - restarting the
   phone app doesn't reboot the device, so nothing re-triggers a connection attempt.
   `ConnectWifiAsync` (opcode `0x31`, reuses stored credentials) was already implemented in
   `BleService` but never surfaced in the UI. Fix: `MainViewModel.ToggleWifi` now shows an
   action sheet ("Reconnect (saved network)" vs "Enter new network...") instead of jumping
   straight to the SSID/password prompt when disconnected/failed.

Both fixes build cleanly for `net10.0-windows10.0.19041.0`; Android build was interrupted
locally by an unrelated `java.exe`/PATH environment issue (not a code regression - the C#
compile step itself succeeded first).

### Not done yet (app side)

- No automatic periodic retry of the Wi-Fi path after a TCP failure (Scenario D); a
  reconnect currently only re-attempts on the next unsolicited/queried Wi-Fi status change.
- No TCP authentication/token (open point, see `doc/communication_protocol.md`).

### Build status

Firmware builds successfully (`idf.py build`) and has been validated on real ESP32-S3
hardware for BLE provisioning, Wi-Fi connection, and the TCP command server.

### Session 2026-08-24 (continued): OTA firmware updates end-to-end

Goal: implement and validate over-the-air (OTA) firmware updates from the MPHEditor app via the Wi-Fi command transport.

Completed

1. **Firmware OTA support:**
   - New `firmware/components/ota_manager/` component with `ota_manager_start`, `ota_manager_write`, `ota_manager_commit` using ESP-IDF `esp_ota_*` APIs.
   - `firmware/partitions.csv` updated to include `ota_0`, `ota_1`, and `otadata` partitions for a 16 MiB flash.
   - `firmware/sdkconfig.defaults` configured for 16 MB flash and the custom partition table.
   - `command_dispatch.c` added opcodes `0x40`-`0x42` (`OTA_START`, `OTA_CHUNK`, `OTA_COMMIT`) and `0x50` (`GET_VERSION`).
   - `main.c` initializes the OTA manager and added a console `version` command.

2. **App-side OTA service and UI:**
   - `MPHEditor/Services/IFirmwareUpdateService.cs` / `FirmwareUpdateService.cs`: scan firmware packages, read device version, and send OTA commands with SHA-256 verification and progress reporting.
   - `IWifiCommandService` / `WifiCommandService`: added `SendRawCommandAsync` and `SendCommandNoReplyAsync` for `GET_VERSION` and `OTA_COMMIT` (no reply because the device restarts).
   - `MainViewModel` / `MainPage.xaml`: OTA update button with progress bar, auto-check on Wi-Fi transport active.
   - Firmware package discovery simplified: drop `manifest.json`, derive version from `firmware_<version>.bin` filename, compute SHA-256 at scan. Only one `.bin` is allowed at a time.

3. **End-to-end validation:**
   - `GET_VERSION` read correctly from the device over Wi-Fi (`0.1.0.0`).
   - OTA transfer completed: `OTA_START` -> `OTA_CHUNK` -> `OTA_COMMIT`, device restarted, and booted the new image from `ota_0`.
   - Verified that an older `.bin` version (`0.0.1.0`) does not trigger the update button.
   - Added documentation in `doc/communication_protocol.md` and `doc/MHLSpecification.md`.

### Build status

.NET solution builds successfully for both `net10.0-windows10.0.19041.0` and `net10.0-android`.
Firmware builds and has been flashed; OTA update is validated on real ESP32-S3 hardware.

## Session 2026-08-26: SettingsPage et setting Language

### Completed

1. **SettingsPage accessible depuis le hamburger menu :**
   - `MPHEditor/Pages/SettingsPage.xaml` et `SettingsPage.xaml.cs` : page affichant la version de l'application et la version du firmware du périphérique connecté.
   - `MPHEditor/ViewModels/SettingsViewModel.cs` : injection de `ISettingsService`, récupération de la version du programme et du firmware, chargement/sauvegarde du paramètre de langue.
   - `MPHEditor/AppShell.xaml` : ajout de l'entrée "Settings" dans le menu flyout.
   - `MPHEditor/MauiProgram.cs` : enregistrement `SettingsPage` et `SettingsViewModel` dans le DI.

2. **Paramètre de langue persistant :**
   - `MPHCore/Models/MPHAppSettings.cs` : ajout de la propriété `Language` (`"en"` / `"fr"`, défaut `"en"`).
   - `MPHCore/Localization/CultureService.cs` : nouvelle classe statique `CurrentLanguage` pour permettre aux modèles d'accéder à la langue sans injection.
   - `MPHEditor/ViewModels/MainViewModel.cs` : initialisation de `CultureService.CurrentLanguage` depuis les settings au démarrage.
   - `MPHEditor/ViewModels/SettingsViewModel.cs` : `LoadLanguageAsync` / `SaveLanguageAsync` synchronisent `CultureService.CurrentLanguage`.

3. **Utilisation de la langue dans les modèles :**
   - `MPHCore/Models/MPHElements.cs` : `DisplaySummary` et `DisplayDetail` utilisent `CultureService.CurrentLanguage` au lieu de `"en"` en dur, avec fallback sur la première valeur non vide.
   - `MPHEditor/Pages/SettingsPage.xaml` : switch `IsFrench` (TwoWay) lié à `SettingsViewModel`, label `SelectedLanguage`, et message indiquant qu'un redémarrage est nécessaire pour que le nouveau langage prenne plein effet.

### Build status

Build `net10.0-android` validé sans erreur.

## Session 2026-08-27: EditPage fixes et timing de lecture

### Completed

1. **Champ `Updated` rafraîchi à la sauvegarde d'une séquence :**
   - `MPHEditor/ViewModels/EditViewModel.cs` : `SaveSequenceAsync` déclenche maintenant `OnPropertyChanged(nameof(SequenceLastUpdatedFormatted))` après l'affectation de `Sequence.LastUpdated = DateTime.Now`. Auparavant la date était bien sauvée mais l'UI du label `Updated` ne se rafraîchissait pas.

2. **Amélioration de la réactivité du StepEditor pendant la lecture :**
   - `MPHEditor/Services/SequencePlayerService.cs` : `ContinueTimerAsync` passe de `Task.Delay(100)` à `Task.Delay(50)`, ce qui double la fréquence de mise à jour de `CurrentPosition` (20 Hz). Le `StepEditor` suit désormais beaucoup plus vite le step actuel joué par le firmware.
   - Diagnostic confirmé : le firmware avance les steps de manière autonome (`sequence_tick` toutes les 10 ms, `apply_step` met à jour les LEDs). L'application n'envoie pas de commande OSC au changement de step : `SetCurrentStepIndex` déclenche juste `OnPropertyChanged(nameof(CurrentStep))`, ce qui fait `StepEditor.RebuildEditor()` et affiche les nouveaux oscillateurs. La commande `StepChangedCommand` n'est levée que quand l'utilisateur modifie manuellement un oscillateur.

### Remarques / idées à conserver

- Optimisation possible du `StepEditor` : éviter le `RebuildEditor()` complet (re-création des 5 `OscillatorEditor`) à chaque changement de step, et mettre à jour les contrôles existants en place.
- Le timer pourrait être descendu plus bas si nécessaire, mais attention à la charge CPU du rebuild à chaque tick.

### Build status

Build `net10.0-android` validé à la fin de la session (après les changements sur `EditViewModel` et `SequencePlayerService`).

## Session 2026-08-31: Fan control, temperature sensing, and automatic thermal management (firmware side)

Goal: add active cooling (fan speed control + temperature readout) for the LED plate, and an
automatic thermal protection loop, plus a way for the app to query temperature/fan speed.

### 1. `fan_control` component

- New `Firmware/components/fan_control/`: LEDC PWM output on `GPIO18` (25 kHz, dedicated
  `LEDC_TIMER_1`/`LEDC_CHANNEL_5`) driving the fan speed, and a PCNT (hardware pulse counter)
  unit on `GPIO17` counting tachometer edges, sampled once per second by an `esp_timer` to
  compute RPM.
- **Bug found and fixed**: `fanrpm` always returned 0 on hardware. Root cause: `pcnt_new_channel`
  leaves the GPIO as a floating input; the fan's open-collector tachometer output needs a
  pull-up. Fix: `gpio_set_pull_mode(FAN_CONTROL_TACHO_GPIO, GPIO_PULLUP_ONLY)` after channel
  creation. The ESP32-S3's internal pull-up (~45 kOhm) was sufficient - no external resistor
  needed.
- Console commands `fanspeed <0-100>` and `fanrpm` added in `main.c`.
- Validated on hardware: PWM speed control audibly/visibly works, RPM readout matches expected
  behavior after the pull-up fix.

### 2. `temp_sensor` component (TMP36)

- New `Firmware/components/temp_sensor/`: reads a TMP36 analog sensor via the ADC1 oneshot
  driver (`esp_adc`), 16-sample averaging, `adc_cali_curve_fitting` calibration, TMP36 transfer
  function (`(mV - 500) / 10`).
- **Design decision**: the sensor is wired to `GPIO8` (`ADC1_CH7`), not `GPIO16` (`ADC2_CH6`) as
  originally planned, because the ESP32-S3 shares ADC2 with the Wi-Fi driver - ADC2 readings are
  unreliable while Wi-Fi is active, which this firmware requires. User confirmed a spare wire was
  already available on `GPIO8`.
- Console command `temp` added.
- Validated on hardware after rewiring: ~23.5 degC ambient, ~28.3 degC when touched by a finger -
  readings consistent with reality (though the physical contact between the TMP36 and the
  aluminum LED plate, via thermal pads, is not perfect).
- Bench test: all LEDs at maximum brightness for ~10 minutes reached ~50 degC on the plate
  (confirmed independently with a laser thermometer). Noctua fan noise: inaudible below 50%
  duty, barely audible at 70%, only slightly audible above 70-80%.

### 3. `thermal_control` component (automatic fan/brightness curve)

- New `Firmware/components/thermal_control/`: ties `temp_sensor` + `fan_control` + `led_control`
  together. A 2 s `esp_timer` samples the temperature and, while automatic mode is enabled, drives
  the fan duty and a brightness safety factor.
- Curve, tuned interactively with the user based on the bench test above:
  - Below 32 degC: fan off (lowered from an initial 35 degC after testing showed the plate never
    exceeded ~40-45 degC at full brightness).
  - 32-55 degC: fan duty ramps linearly 0% -> 100%.
  - 55-65 degC: fan at 100% duty.
  - Above 65 degC: fan stays at 100%, LED global brightness is progressively reduced (factor 1.0
    down to 0.3 by 80 degC). **This upper range is a conservative placeholder, not empirically
    validated** - real LED/thermal behavior above 65 degC has not been measured yet.
- Automatic mode is **enabled by default** (normal operating mode - the app should not need to
  manage cooling explicitly). A manual `fanspeed <percent>` command disables it; `fanspeed auto`
  re-enables it. Manual brightness changes (`bright`/`BRIGHTNESS` opcode) do not disable automatic
  mode - `thermal_control_set_user_brightness()` treats the value as a baseline and keeps applying
  the current safety factor on top of it.
- `main.c`: `led_control_set_global_brightness(0.8f)` at boot replaced with
  `thermal_control_set_user_brightness(0.8f)`; `bright` console command now routes through
  `thermal_control` as well.

### 4. BLE/Wi-Fi opcode to query temperature + fan RPM

- `command_dispatch.c`: new opcode `0x51` `GET_THERMAL_STATUS` (no payload), returning a 6-byte
  status payload (echoed opcode, result, temperature x10 as signed int16 LE, RPM as uint16 LE).
  Works over both BLE and Wi-Fi/TCP (same dispatch core). Intended to be polled by the app
  periodically (e.g. once a minute) rather than pushed by the firmware.
- Documented in `doc/communication_protocol.md` (opcode table, Thermal Status Reply section).

### 5. `Firmware/doc/FirmwareArchitecture.md` full rewrite

The document was found to be significantly out of date (still described a since-removed `comms`
component, listed only 6 of the 13 actual components, described an outdated production-mode LED
blink pattern, etc.). Rewritten end to end: real repository layout, all 13 components (including
`fan_control`/`temp_sensor`/`thermal_control` and the `ble`/`wifi_manager`/`command_tcp`/
`command_dispatch`/`ota_manager` split that replaced `comms`), updated data-flow diagram, real
FreeRTOS tasks/timers table, corrected Build Modes / Production Mode description, new Console
Commands section, and a cleaned-up TBD section (removed already-implemented items, added the
real remaining gaps: unvalidated >65 degC thermal curve, no watchdog, no calibration/factory
settings persistence, app-side transport selection/TCP auth still pending).

### Build status

Firmware builds successfully (`idf.py build`) and all new console commands (`fanspeed`,
`fanrpm`, `temp`) were validated on real ESP32-S3 hardware.

### Not done yet

- Thermal safety curve above 65 degC (brightness reduction) is unvalidated - needs longer bench
  testing once the TMP36 is properly fixed to the plate.
- TMP36 is not yet physically fixed/glued to the aluminum plate (still resting via thermal pads
  during testing).
- App-side (MPHEditor) support for `GET_THERMAL_STATUS` (periodic temperature/fan RPM polling and
  display) - planned for the next session.

## Session 2026-09-02: App-side thermal status polling and display (MPHEditor)

Goal: consume the firmware's `GET_THERMAL_STATUS` opcode (`0x51`, see previous session) from the
app - periodic polling plus a small UI readout on every page.

### 1. Transport layer

- `MPHEditor/Services/ThermalStatus.cs`: new `ThermalStatus(TemperatureCelsius, FanRpm)` record
  with `FromPayload(byte[])` decoding the 6-byte reply (temperature x10 signed int16 LE, RPM
  uint16 LE).
- `IBleService`/`BleService`: added `ThermalStatusChanged` event and `GetThermalStatusAsync()`.
  `OnStatusCharacteristicUpdated` now also recognizes the 6-byte thermal payload (in addition to
  the existing 2-byte status and 8-byte Wi-Fi status cases). `GetThermalStatusAsync` routes over
  whichever transport is currently active (Wi-Fi via `SendRawCommandAsync`, falling back to BLE
  on failure), with symmetric `Information`-level logging on both paths (the Wi-Fi branch was
  initially silent - fixed same session after being flagged as surprising in the logs).

### 2. `IThermalService` / `ThermalService`

- New `MPHEditor/Services/IThermalService.cs` / `ThermalService.cs`, registered as a singleton in
  `MauiProgram.cs`. Automatically starts/stops a polling loop based on
  `IBleService.ConnectedChanged` (poll every 30 s - lowered from an initial 60 s by the user;
  10 s retry delay on failure). Exposes `TemperatureCelsius`/`FanRpm`/`LastUpdated` via
  `INotifyPropertyChanged`, a `ThermalStatusUpdated` event, and a `RefreshAsync()` for on-demand
  queries outside the regular poll cadence.

### 3. UI wiring (MainViewModel owns the values, other VMs forward them)

- `MainViewModel`: injects `IThermalService`, subscribes to `ThermalStatusUpdated`, exposes
  `ThermalTemperatureText`/`ThermalFanRpmText` (formatted strings, e.g. `"34.4 \u00b0C"` /
  `"420 RPM"`). Also added `WifiNotConnected` (`CurrentWifiState == Disconnected`) used to hide
  the BLE icon/`ActivityIndicator` on narrow layouts once Wi-Fi is active.
- `EditViewModel`/`PlayerViewModel`/`RealtimeEditorViewModel`: forward
  `ThermalTemperatureText`/`ThermalFanRpmText` (and, for `RealtimeEditorViewModel`, also
  `WifiIcon`/`WifiStatusMessage`/`ToggleWifiCommand`/`WifiNotConnected` plus its own
  `IsConnected`/`IsConnecting`/`BleIcon`/`ToggleBleCommand`, which that page didn't have before)
  from the shared `MainViewModel` singleton via the existing `_mvm.PropertyChanged` forwarding
  pattern.
- `MainPage.xaml`: `Border` with temperature/RPM labels added to the bottom status row.
- `PlayerPage.xaml`: same `Border` added to the player control row; BLE icon/`ActivityIndicator`
  hidden via `WifiNotConnected` to save horizontal space on phones once Wi-Fi is active (kept
  visible on `EditPage`/`MainPage`, which run on tablets/desktop with more room).
- `EditPage.xaml`: same `Border` inserted before the Wi-Fi/BLE icons in the player controls row
  (added one grid column, shifted the two icon columns by one).
- `RealtimeEditorPage.xaml`: top row converted from `HorizontalStackLayout` to a `Grid` with a
  flexible (`*`) column so the trailing thermal/Wi-Fi/BLE block stays pinned to the right edge
  regardless of window width.

### Diagnostic note

- Right after implementing this, `GetThermalStatusAsync` consistently timed out with
  `opcode=0x51 result=0x01` (2-byte reply) in the log. Root cause: the ESP32 was still running a
  firmware build predating the `0x51` opcode, so `command_dispatch.c`'s `default:` branch (unknown
  opcode -> `result = 0x01`) was firing. Not an app bug - resolved by reflashing the device with
  the current firmware; confirmed working afterwards (`temperature=34.4C fanRpm=420` decoded
  correctly over both BLE and Wi-Fi).

### Build status

Solution builds successfully for both `net10.0-windows10.0.19041.0` and `net10.0-android`.
Thermal polling validated end-to-end on real hardware over both BLE and Wi-Fi transports.

### Not done yet

- No firmware-side automated test for `GET_THERMAL_STATUS` beyond manual validation.
- Thermal display is read-only (no manual fan override exposed in the app UI yet).
