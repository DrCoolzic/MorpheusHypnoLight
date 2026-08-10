# MorpheusHypno - Progress Notes

Last updated: 2026-08-10

## Session summary (Editor/Player mode + MainPage UI)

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

## Session 2 (2026-08-06): PlayerPage adapted from old Morpheus project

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

### Terminé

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
