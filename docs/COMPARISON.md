# How CineAdapt compares

Research done in December 2026: what people search for, what they find, and where those options stop short. Product details below come from each vendor's own pages or community posts. Check them yourself before relying on them; vendors change their products.

## What people are asking for

Searches and forum threads keep coming back to two needs:

1. **"Skip scenes / filter movies I own"**: families, teachers and religious communities who want to watch their own copies without specific scenes. Examples: a [Plex profanity filter request](https://forums.plex.tv/t/profanity-filter/182952), [Plex EDL support requests](https://forums.plex.tv/t/add-support-for-edl-files/937210), and a [VLC forum request for automatic skipping](https://forum.videolan.org/viewtopic.php?p=499165) that describes it as *"a very beneficial feature for families and teachers"*.
2. **"Why doesn't my HDR / Atmos / Dolby Vision work on Windows?"** Setup guides such as the [r/htpc HDR guide](https://r-htpc.github.io/wiki/hdr) list renderer choices, the Windows HDR toggle and passthrough settings that vary by player. Plex and Jellyfin users report the settings as confusing ([Plex HTPC thread](https://forums.plex.tv/t/hdr-metadata-passthrough-plex-htpc-for-windows/794358), [Jellyfin thread](https://forum.jellyfin.org/t-hdr10-plus-support-in-windows)).

## Scene skipping: existing options

| Option | How it works | Where it stops short |
|---|---|---|
| [VidAngel](https://en.wikipedia.org/wiki/VidAngel) | Streaming service with filters | Streaming only, its own catalogue; a court settlement limits titles from some studios |
| [Clean Media Player](https://cleanmediaplayer.com/) | Desktop player for local files, skip files | Paid after a trial |
| [ParentFilter](https://parentfilter.app/) | Playback-time filtering | Subscription |
| [Clean Media Studio](https://cleanmediastudio.com/) | Batch-processes your library into cleaned copies | Makes new files (time, disk space); not a player |
| [Kodi EDL](https://kodi.wiki/view/Edit_decision_list) / [MPlayer EDL](https://mplayerhq.hu/DOCS/HTML/en/edl.html) | A text file next to each video lists times and actions | Written by hand, one file per movie, no editor or validation |
| [sensible-cinema](https://github.com/rdp/sensible-cinema) | Open-source player applying edit lists | Older project, DVD-era workflow |
| [family-safe-player](https://github.com/phanisrikanth9/family-safe-player) | Open-source browser player with AI detection | Detection can miss implied scenes and flag harmless ones (per its README) |

## What CineAdapt does differently

| Need | CineAdapt |
|---|---|
| Free, no account | MIT licensed, runs offline |
| Your own files, untouched | Plays the original file; nothing copied, re-encoded or uploaded |
| Easy to set up | A table editor in the app: Start, End, Length; problems shown as you type; overlapping scenes merged |
| Precise | Skips land on exact frames: on a generated test movie, no video frame from inside a skipped scene was presented during normal playback |
| No way around it by seeking | Every route (seek bar, chapters, ±10 s, arrow keys, remote media keys, internal key bindings) lands outside the scene. Forward seeks into a scene land at its end; backward seeks land 2 s before it |
| One switch for the household | **Family mode** applies to every movie; turning it off keeps the scenes saved |
| Private | Stores only times, under a SHA-256 of the file name and size: no titles, paths or history |
| Survives device changes | Plugging in headphones or switching displays reopens playback at the same spot with the scenes still enforced |

**Not yet:** shared/community scene lists, profanity muting, automatic detection. These are on the [roadmap](../ROADMAP.md); contributions are welcome.

## HDR and surround on Windows

| Common pain | CineAdapt |
|---|---|
| Choosing between renderers and dozens of settings | One automatic plan from what the file contains and what the display and audio device report |
| "Is Atmos actually playing?" | The Playback panel separates *source*, *submitted* and *confirmed*; it never claims Atmos or Dolby Vision from metadata alone |
| Dolby Vision on Windows | Detected and reported honestly. As the forums note, Windows has no DV passthrough, so CineAdapt plays the HDR10 base or tone-maps to SDR |
| Plugging in headphones mid-movie | Device changes are detected; playback re-plans and resumes at the same position |

## Sources

- [Plex: profanity filter request](https://forums.plex.tv/t/profanity-filter/182952)
- [Plex: EDL support request](https://forums.plex.tv/t/add-support-for-edl-files/937210)
- [VideoLAN forum: auto-skip unwanted parts](https://forum.videolan.org/viewtopic.php?p=499165)
- [Kodi wiki: Edit decision list](https://kodi.wiki/view/Edit_decision_list)
- [MPlayer docs: EDL](https://mplayerhq.hu/DOCS/HTML/en/edl.html)
- [VidAngel (Wikipedia)](https://en.wikipedia.org/wiki/VidAngel)
- [Clean Media Player](https://cleanmediaplayer.com/), [Clean Media Studio](https://cleanmediastudio.com/), [ParentFilter](https://parentfilter.app/)
- [sensible-cinema](https://github.com/rdp/sensible-cinema), [family-safe-player](https://github.com/phanisrikanth9/family-safe-player)
- [r/htpc HDR setup guide](https://r-htpc.github.io/wiki/hdr)
- [Plex HTPC HDR passthrough thread](https://forums.plex.tv/t/hdr-metadata-passthrough-plex-htpc-for-windows/794358), [Jellyfin HDR10+ on Windows thread](https://forum.jellyfin.org/t-hdr10-plus-support-in-windows)
