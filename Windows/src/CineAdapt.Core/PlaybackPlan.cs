using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;

namespace CineAdapt.Core {
    internal enum PictureMode {
        Automatic, Hdr10Base, Sdr
    }
    internal enum SoundMode {
        Automatic, Pcm, Bitstream
    }

    internal sealed class PlaybackPlan {
        internal PictureMode Picture; internal SoundMode Sound;
        internal string[] BitstreamCodecs = new string[0];
        internal string Reason;
        internal bool HdrAvailable;
        internal bool Verified {
            get {
                return false;
            }
        }
    }

    internal static class Optimizer {
        internal static PlaybackPlan Decide(PictureMode picture, SoundMode sound, AudioSnapshot audio) {
            return Decide(picture, sound, audio, null);
        }
        internal static PlaybackPlan Decide(PictureMode picture, SoundMode sound, AudioSnapshot audio, DisplaySnapshot display) {
            bool digital = audio != null && audio.DigitalDisplay;
            string[] codecs = audio == null ? new string[0] : audio.Encoded.ToArray();
            bool eligible = digital && codecs.Length > 0;
            var plan = new PlaybackPlan { Picture = picture, Sound = sound, HdrAvailable = display != null && display.Hdr && display.Error == null, BitstreamCodecs = (sound != SoundMode.Pcm && eligible) ? codecs : new string[0] };
            plan.Reason = plan.BitstreamCodecs.Length > 0 ? "Driver accepted encoded-format queries. Request unchanged bitstream; receiver confirmation is unavailable." : "Decode to channel PCM; WASAPI negotiates the active output. Object presentation is not preserved by channel PCM.";
            if (sound == SoundMode.Bitstream && !eligible)
                plan.Reason = "Bitstream unavailable on the measured route; using channel PCM. A receiver or encoded-format advertisement has not been confirmed.";
            return plan;
        }
    }
}
