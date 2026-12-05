using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CineAdapt.Windows {
    internal static class Theme {
        internal static readonly Color Canvas=Color.FromArgb(12,14,18),Panel=Color.FromArgb(21,24,30),Tile=Color.FromArgb(30,34,42),Ink=Color.FromArgb(233,233,237),Muted=Color.FromArgb(158,168,184),Accent=Color.FromArgb(239,209,160);
        internal static void Form(Form f) { f.BackColor=Canvas; f.ForeColor=Ink; f.Font=new Font("Segoe UI",10); f.StartPosition=FormStartPosition.CenterScreen; f.AutoScaleMode=AutoScaleMode.Dpi; }
        internal static Button Button(string text,EventHandler click) { var b=new Button { Text=text,AutoSize=true,MinimumSize=new Size(85,36),FlatStyle=FlatStyle.Flat,BackColor=Tile,ForeColor=Ink,Margin=new Padding(4),Padding=new Padding(9,3,9,3) }; b.FlatAppearance.BorderColor=Color.FromArgb(53,59,71); b.Click+=click; return b; }
        internal static Label Label(string text,int size,Color color) { return new Label { Text=text,AutoSize=true,Font=new Font("Segoe UI",size),ForeColor=color,Margin=new Padding(0,0,0,10) }; }
        internal static ComboBox Choice(string[] items) { var box=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,Width=190,BackColor=Tile,ForeColor=Ink,FlatStyle=FlatStyle.Flat,Margin=new Padding(5) }; box.Items.AddRange(items); box.SelectedIndex=0; return box; }
        internal static TextBox Readout() { return new TextBox { Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None,BackColor=Panel,ForeColor=Ink,Font=new Font("Segoe UI",10),Dock=DockStyle.Fill,TabStop=false }; }
        internal static string Clock(double seconds) { if(seconds<0||Double.IsNaN(seconds)||Double.IsInfinity(seconds)) return "--:--"; var t=TimeSpan.FromSeconds(Math.Min(seconds,TimeSpan.MaxValue.TotalSeconds/2)); return t.TotalHours>=1 ? ((int)t.TotalHours)+t.ToString(@"\:mm\:ss") : t.ToString(@"mm\:ss"); }
    }
    internal sealed class TrackChoice {
        internal object Id; internal string Label; public override string ToString() { return Label; }
    }
    internal static class Diagnostics {
        internal static string Source(PlaybackBackend backend) {
            var text=new StringBuilder("SOURCE\r\n"); text.AppendLine("Duration: "+Theme.Clock(Json.Number(backend.Property("duration"),-1)));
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
