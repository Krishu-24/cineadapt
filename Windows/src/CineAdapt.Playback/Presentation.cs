using System;
using System.Linq;
using System.Text;

namespace CineAdapt.Windows {
    internal sealed class SourcePresentation {
        internal object[] Tracks=new object[0]; internal string Picture="Inspecting container…",Sound="Audio tracks",PictureDetail,SoundDetail;
        internal string[] AudioTrackDescriptions=new string[0],HeaderFormats=new string[0];
        internal string SourceDetails="",VideoDelivery,AudioDelivery,VideoDetail,AudioDetail;
        internal static SourcePresentation From(PlaybackBackend backend) {
            var state=new SourcePresentation { Tracks=Json.Array(backend.Property("track-list")) };
            object video=state.Tracks.FirstOrDefault(t=>Json.Text(Json.Get(t,"type"))=="video");
            object[] audio=state.Tracks.Where(t=>Json.Text(Json.Get(t,"type"))=="audio").ToArray();
            state.HeaderFormats=audio.Select(t=>Codec(Json.Text(Json.Get(t,"codec")))).Distinct().ToArray();
            state.AudioTrackDescriptions=audio.Take(64).Select(t=>"Track "+Json.Text(Json.Get(t,"id"))+" · "+SourceCodec(t)+" · "+Json.Text(Json.Get(t,"demux-channel-count"))+" channels · "+(Json.Number(Json.Get(t,"demux-samplerate"),0)/1000).ToString("0.###")+" kHz").ToArray();
            if(video!=null) {
                string codec=Codec(Json.Text(Json.Get(video,"codec"))); double w=Json.Number(Json.Get(video,"demux-w"),0),h=Json.Number(Json.Get(video,"demux-h"),0);
                state.Picture=codec+(w>0 ? " · "+w+" × "+h : "");
                object parameters=backend.Property("video-params"); string gamma=Json.Text(Json.Get(parameters,"gamma"));
                string pixel=Json.Text(Json.Get(parameters,"hw-pixelformat")??Json.Get(parameters,"pixelformat"));
                string depth=pixel.IndexOf("10",StringComparison.Ordinal)>=0 ? "10-bit" : pixel=="nv12"||pixel=="yuv420p" ? "8-bit" : "";
                state.Picture+=(depth.Length>0 ? " · "+depth : "")+(gamma=="pq" ? " · PQ" : gamma=="hlg" ? " · HLG" : "");
                double fps=Json.Number(Json.Get(video,"demux-fps"),0); state.PictureDetail=fps>0 ? fps.ToString("0.###")+" fps nominal" : null;
            }
            object selected=audio.FirstOrDefault(t=>Object.Equals(Json.Get(t,"id"),backend.Property("aid")));
            object source=selected??(audio.Length==1 ? audio[0] : null);
            state.Sound=source==null ? audio.Length+" audio tracks" : Codec(Json.Text(Json.Get(source,"codec")));
            if(source!=null&&SourceCodec(source)!=state.Sound) state.SoundDetail=SourceCodec(source)+" in source; output shown separately";
            if(source!=null) state.SoundDetail=(state.SoundDetail==null ? "" : state.SoundDetail+"\n")+Json.Text(Json.Get(source,"demux-channel-count"))+" channels · "+(Json.Number(Json.Get(source,"demux-samplerate"),0)/1000).ToString("0.###")+" kHz";
            state.SourceDetails=Diagnostics.Source(backend);
            string hw=Json.Text(backend.Property("hwdec-current")); state.VideoDelivery=hw=="no" ? "Software decode" : hw=="Unavailable" ? "Decoder not reported" : "Hardware decode · "+hw;
            object target=backend.Property("video-target-params"); state.VideoDetail=target==null ? "Renderer target unavailable" : Json.Text(Json.Get(target,"primaries"))+" · "+Json.Text(Json.Get(target,"gamma"));
            object output=backend.Property("audio-out-params"); state.AudioDelivery=output==null ? "Output not reported" : Json.Text(Json.Get(output,"channels"))+" PCM · "+(Json.Number(Json.Get(output,"samplerate"),0)/1000).ToString("0.###")+" kHz";
            string format=Json.Text(Json.Get(output,"format")); if(format.StartsWith("spdif",StringComparison.OrdinalIgnoreCase)) state.AudioDelivery="Compressed bitstream submitted";
            state.AudioDetail="Receiver rendering unverified";
            return state;
        }
        internal static string Codec(string codec) { switch(codec) { case "h264":return "H.264"; case "hevc":return "HEVC"; case "truehd":return "Dolby TrueHD"; case "ac3":return "Dolby Digital (AC-3)"; case "eac3":return "Dolby Digital Plus (E-AC-3)"; case "dts":return "DTS family"; default:return codec.ToUpperInvariant(); } }
        internal static string SourceCodec(object track) {
            string codec=Json.Text(Json.Get(track,"codec")),profile=Json.Text(Json.Get(track,"codec-profile"));
            // Only the decoder's explicit profile identifies object metadata.
            // A TrueHD/E-AC-3 codec or marketing filename alone is insufficient.
            if(codec=="truehd"&&profile=="Dolby TrueHD + Dolby Atmos") return "Dolby TrueHD + Dolby Atmos";
            return Codec(codec);
        }
    }
    internal static class Diagnostics {
        internal static string Source(PlaybackBackend backend) {
            var text=new StringBuilder("SOURCE\r\n"); text.AppendLine("Duration: "+Timecode.Clock(Json.Number(backend.Property("duration"),-1)));
            if(backend.Container!=null)text.AppendLine(backend.Container.Summary);
            int count=0; foreach(object track in Json.Array(backend.Property("track-list"))) {
                if(++count>64) break;
                text.Append("#").Append(Json.Text(Json.Get(track,"id"))).Append(" ").Append(Json.Text(Json.Get(track,"type"))).Append(" · ").Append(Json.Text(Json.Get(track,"codec")));
                foreach(string key in new[]{"demux-w","demux-h","demux-fps","demux-channel-count","demux-samplerate","lang","title"}) { object value=Json.Get(track,key); if(value!=null) { string item=Json.Text(value); text.Append(" · ").Append(key).Append(": ").Append(item.Length>160 ? item.Substring(0,160) : item); } }
                text.AppendLine();
            }
            object video=backend.Property("video-params");
            if(video!=null) text.AppendLine("Picture tags: "+Json.Text(Json.Get(video,"primaries"))+" · "+Json.Text(Json.Get(video,"gamma"))+" · "+Json.Text(Json.Get(video,"colorlevels"))+" · "+Json.Text(Json.Get(video,"hw-pixelformat")??Json.Get(video,"pixelformat")));
            return text.ToString();
        }
        internal static string Report(PlaybackBackend backend,AudioSnapshot audio,DisplaySnapshot display,PictureMode picture,SoundMode sound) {
            var text=new StringBuilder(Source(backend));
            text.AppendLine("\r\nREQUESTED (UNVERIFIED)"); text.AppendLine("Picture: "+picture+" · Sound: "+sound); text.AppendLine(Optimizer.Decide(picture,sound,audio).Reason);
            text.AppendLine("\r\nBACKEND OBSERVED");
            foreach(string key in new[]{"hwdec-current","current-vo","current-ao","video-dec-params","video-out-params","video-target-params","audio-codec-name","audio-params","audio-out-params","audio-device","container-fps","estimated-vf-fps","display-fps","avsync","frame-drop-count","decoder-frame-drop-count","mistimed-frame-count","vo-delayed-frame-count","seekable","demuxer-cache-state"}) text.AppendLine(key+": "+Json.Write(backend.Property(key)));
            text.AppendLine("Rebuffers after playback began: "+backend.Rebuffers); text.AppendLine("Latest backend seek completion: "+backend.LastSeekMilliseconds.ToString("0")+" ms (not physical A/V settling)");
            text.AppendLine("\r\nDEVICE API READINGS"); text.AppendLine(display.Summary); text.AppendLine(audio.Summary);
            text.AppendLine("\r\nPHYSICAL OUTPUT"); text.AppendLine("Receiver format, panel luminance/color, audible A/V sync and head tracking: unverified.");
            text.AppendLine("\r\nFIDELITY LIMITS"); text.AppendLine("PCM may omit Atmos/DTS:X objects and the Windows mixer may remix/resample. No lossy re-encoding is requested. GPU HDR processing is not certified Dolby Vision or HDR10+ delivery. Profile 7 FEL reconstruction and a Windows TrueHD object renderer are not implemented. Source/decoder metadata is not proof of display consumption.");
            text.AppendLine("\r\nISOLATION"); text.AppendLine("AppContainer · no network capabilities · selected read-only file handle · private inherited IPC · child processes blocked · bounded job memory · no playback history");
            return text.ToString();
        }
    }
}
