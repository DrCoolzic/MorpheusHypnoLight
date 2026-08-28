# Things to do

## General

- [ ] Currently Metadata.json files contains bilingual information (English and French versions in 3 fields). We do not need this anymore, we can just have one language in metadata. We should define a new metadata files format (with new version), and when reading if old metadata files are found they should be be converted to the new format.
- [ ] does it make sense to allow going from EditPage or PlayPage to RealtimePage
- [x] Set windows size (height & width) on windows platform so that EditPage fit

## Controls

- [x] When we do a copy of a modulator or oscillator object => information is saved and object border is highlighted. If we change parameters in the selected object the saved information keep values at time of copy which can be misleading. Would be nice that if a parameter is modified the object is "deselected" 'normal border) and saved info is cleared
- [x] when no info saved => paste button are disabled

## Main Page

- [x] implement code behind add /delete sequence button
- [x] implement code behind add / delete collection

## Player Page

- [ ] 

## Edit Sequence Page

### Implement/improve

- [x] **Waveform with overlaid timeline**. This imply import waveform repertory from Morpheus
- [x] implement CutStep
- [x] implement MoveBorder
- [ ] implement RandomizeStep
- [ ] implement RandomizeProperties
- [ ] Should we have an Add Sound to sequence ? Now that we removed language selection, adding sound to a sequence consists to copy a sound file - selected by a file selector - to the sequence diectory with the name sound.mp3
- [ ] Should we have an Edit Metadata button ?

### Bugs

- [x] updating step parameters does not send update_step ble command
- [x] When entering the EditPage the sequence is not sent to the MHL until play is pressed. This delay the start of sequence. Sequence should be send immediately and any change in parameters should be send via UpdateStep. After test it seems that is sequenced is transfered on appearing but retransfered each time transition from stop to play!
- [x] Global brigthness not working?
- [x] realtime update param not working? need to restart sequence play
- [x] When a changing duration in a step results in moving the cursor in another step the "current step" - and associated information - is not updated.
- [x] Append/delete/insert problems
- [x] Exit from page while in play/pause => led stay on

## Realtime Page



