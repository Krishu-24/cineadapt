# Family mode guide

Family mode skips the scenes you choose in movies you own. It is one switch for the whole household: when it is on, every movie skips its saved scenes; when it is off, they play, and the scenes stay saved for next time.

![Family mode editor](images/family-mode-editor.png)

## Choose scenes to skip

1. Select a movie in the library (or open **Playback settings** ⚙ while it plays).
2. Select **Scenes to skip…**.
3. Select **Add scene** and type the **Start** and **End** times. Formats: `h:mm:ss` or `mm:ss`, with up to three decimals, for example `1:02:30.5`.
4. Select **Save**.

Tips:

- Find exact times by pausing the movie: the time is shown at the left of the seek bar, and hovering over the seek bar shows the time under the pointer.
- Start a little early and end a little late; a skipped second of story is better than a missed frame.
- Overlapping or touching scenes are fine: the editor says which rows will be joined, and saves them as one.
- To enter many scenes at once, paste lines like `00:12:30 - 00:13:48` (one per line) into any Start or End field.
- **Clear all** removes this movie's scenes after a confirmation. Other movies keep theirs.

## What happens during playback

| You do | CineAdapt does |
|---|---|
| Play normally | Stops just before the scene and continues right after it. A notice says what was skipped |
| Seek forward into a scene | Lands at the scene's end |
| Seek backward into a scene | Lands 2 s before the scene starts |
| Start a movie inside a scene | Starts at the scene's end |
| A scene runs to the end of the movie | The movie ends where that scene starts |
| Turn Family mode off mid-movie | Scenes play; marks on the seek bar turn faint |
| Turn it back on inside a scene | Moves past the scene at once |

The transport bar shows a **Family mode · N scenes** pill (select it to switch Family mode on or off), and the scenes appear as red marks on the seek bar.

## Keyboard and remote

| Key | In the editor |
|---|---|
| ↑ / ↓ | Same field in the previous / next row; below the last row: Add scene, the Family mode switch, then the buttons |
| ← / → | Between Start, End and the remove button (at the edge of the text) |
| Enter | Start → End → next row (adds a row at the end) |
| Delete (on ×) | Remove that row |
| Ctrl+S or Ctrl+Enter | Save |
| Esc or remote Back | Cancel |

## Privacy and storage

- Saved in `%LOCALAPPDATA%\CineAdapt\marked-scenes.json` on this PC only. The name dates from before the feature was called Family mode.
- Each movie is identified by a SHA-256 of its **file name and size**. No path, title or watch history is stored. Renaming or re-encoding a file gives it a new identity.
- Delete everything by deleting that file, or use **Clear all** per movie.

## Accuracy and limits

Checked automatically on a generated test movie whose every frame and millisecond is numbered:

- No video frame from inside a skipped scene was presented during normal playback.
- Audio stops up to 2 ms before each scene; after a jump, at most one audio sample (about 0.02 ms) from the scene's last millisecond can play.
- With HDMI bitstream audio (sending Atmos/DTS to a receiver), a cut can only happen at a compressed audio frame boundary. This has not been measured on a receiver.

## Planned

- Share and import scene lists.
- Mute ranges (for language) as well as skipping.

Ideas and pull requests are welcome; see [CONTRIBUTING.md](../CONTRIBUTING.md).
