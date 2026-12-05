using System;
using System.Collections.Generic;

namespace CineAdapt.Core {
    // One object event from the TrueHD object decoder: at source frame `Frame`, move object lane `Lane`
    // to (Right, Front, Up) and set its gain, both reached linearly over `Ramp` frames.
    internal struct ObjectEvent {
        internal ulong Frame;
        internal int Ramp, Lane, GainDb;
        internal float Right, Front, Up;
    }

    // One decoded block: up to 160 frames of up to 16 lanes. Lanes [0, Bed) are named speaker beds;
    // lanes [Bed, Lanes) are objects. Samples are 24-bit-range integers.
    internal sealed class ObjectBlock {
        internal long Pts;
        internal ulong Start;
        internal int Frames, Lanes, Bed;
        internal byte[] Speakers;
        internal int[] Pcm; // [frame * Lanes + lane]
        internal ObjectEvent[] Events;
    }

    // Parser for the block stream the sandboxed decoder helper writes. The bytes are untrusted: every
    // field is bounds-checked here exactly as the Mac renderer checks them, before any arithmetic uses them.
    internal static class ObjectBlocks {
        internal const int Lanes = 16, MaxFrames = 160, MaxEvents = 128, SpeakerLabels = 17;
        // Matches CAObjectBlock in Streaming/TrueHDObjects.h on x64 (the probe static-asserts this size).
        internal const int RecordSize = 13352;
        const int PcmOffset = 40, PoseOffset = 10280, PoseSize = 24;

        internal static List<ObjectBlock> Parse(byte[] raw, int length) {
            if (length < 0 || length > raw.Length || length % RecordSize != 0) throw new FormatException("Object block stream has a partial record.");
            var blocks = new List<ObjectBlock>();
            for (int offset = 0; offset < length; offset += RecordSize) blocks.Add(ParseOne(raw, offset));
            return blocks;
        }

        static ObjectBlock ParseOne(byte[] raw, int o) {
            var block = new ObjectBlock {
                Pts = BitConverter.ToInt64(raw, o), Start = BitConverter.ToUInt64(raw, o + 8),
                Frames = BitConverter.ToUInt16(raw, o + 16), Lanes = BitConverter.ToUInt16(raw, o + 18), Bed = BitConverter.ToUInt16(raw, o + 20)
            };
            int events = BitConverter.ToUInt16(raw, o + 22);
            if (block.Lanes < 1 || block.Lanes > Lanes || block.Bed >= block.Lanes || block.Frames > MaxFrames || events > MaxEvents)
                throw new FormatException("Object block header is out of range.");
            block.Speakers = new byte[block.Bed];
            var seen = new HashSet<int>();
            for (int i = 0; i < block.Bed; i++) {
                int label = raw[o + 24 + i];
                if (label >= SpeakerLabels || !seen.Add(label)) throw new FormatException("Object bed layout is invalid.");
                block.Speakers[i] = (byte)label;
            }
            block.Pcm = new int[block.Frames * block.Lanes];
            for (int f = 0; f < block.Frames; f++)
                for (int l = 0; l < block.Lanes; l++)
                    block.Pcm[f * block.Lanes + l] = BitConverter.ToInt32(raw, o + PcmOffset + (f * Lanes + l) * 4);
            block.Events = new ObjectEvent[events];
            for (int i = 0; i < events; i++) {
                int p = o + PoseOffset + i * PoseSize;
                var e = new ObjectEvent {
                    Frame = BitConverter.ToUInt64(raw, p), Ramp = BitConverter.ToUInt16(raw, p + 8), Lane = raw[p + 10], GainDb = unchecked((sbyte)raw[p + 11]),
                    Right = BitConverter.ToSingle(raw, p + 12), Front = BitConverter.ToSingle(raw, p + 16), Up = BitConverter.ToSingle(raw, p + 20)
                };
                if (e.Lane < block.Bed || e.Lane >= block.Lanes || e.Frame < block.Start || e.Frame > block.Start + 4096 || e.Ramp > 2048 || e.GainDb < -128 || e.GainDb > 15
                    || !InUnit(e.Right) || !InUnit(e.Front) || !InUnit(e.Up)) throw new FormatException("Object event is out of range.");
                block.Events[i] = e;
            }
            return block;
        }

        static bool InUnit(float v) { return v >= -1f && v <= 1f; } // NaN fails both comparisons
    }

    // Where the rendered mix is meant to be heard. Stereo only: it is the output the Mac renderer produces too.
    internal enum ObjectOutput { Speakers, Headphones }

    // Source-timed software renderer for decoded TrueHD bed + objects to stereo.
    //
    // What it is: named bed channels are folded to stereo with fixed ITU-style coefficients; each object is
    // panned from its (right, front, up) position with a constant-power law. For headphones a parametric
    // interaural time and level difference is added.
    // What it is not: it is not Dolby's renderer, and it is not an HRTF binaural renderer. Height is only folded
    // (no elevation cue), and front/back is only a level change. LFE channels are omitted from the stereo mix.
    // Output is unlimited floating point; Peak reports the largest absolute sample so clipping is visible.
    internal sealed class ObjectRenderer {
        const double SampleRate = 48000;
        const int MaxDelay = 40; // samples (~0.83 ms), ring is 64
        readonly ObjectOutput output;
        readonly List<ObjectEvent> pending = new List<ObjectEvent>();
        readonly Dictionary<int, Motion> motion = new Dictionary<int, Motion>();
        readonly Dictionary<int, float[]> history = new Dictionary<int, float[]>();
        ulong? next;
        byte[] layout;
        int lanes;

        internal ObjectRenderer(ObjectOutput output) { this.output = output; }

        internal float Peak { get; private set; }
        internal long FramesRendered { get; private set; }
        internal int ObjectLanes { get { return motion.Count; } }

        // Interleaved stereo for the block's frames. Blocks must be contiguous in source frames.
        internal float[] Render(ObjectBlock block) {
            if (layout == null) {
                layout = block.Speakers; lanes = block.Lanes;
                for (int l = block.Bed; l < block.Lanes; l++) { motion[l] = new Motion(); history[l] = new float[64]; }
            } else {
                if (block.Lanes != lanes || block.Speakers.Length != layout.Length) throw new FormatException("Object layout changed mid-stream.");
                for (int i = 0; i < layout.Length; i++) if (layout[i] != block.Speakers[i]) throw new FormatException("Object bed layout changed mid-stream.");
                if (block.Start != next.Value) throw new FormatException("Object blocks are not contiguous in source frames.");
            }
            if (pending.Count + block.Events.Length > 512) throw new FormatException("Too many pending object events.");
            pending.AddRange(block.Events);
            pending.Sort((a, b) => a.Frame.CompareTo(b.Frame));

            var result = new float[block.Frames * 2];
            for (int f = 0; f < block.Frames; f++) {
                ulong frame = block.Start + (ulong)f;
                while (pending.Count > 0 && pending[0].Frame <= frame) { motion[pending[0].Lane].Set(pending[0]); pending.RemoveAt(0); }
                float left = 0, right = 0;
                for (int b = 0; b < block.Bed; b++) {
                    float x = block.Pcm[f * block.Lanes + b] / 8388608f;
                    float toLeft, toRight; BedGains(block.Speakers[b], out toLeft, out toRight);
                    left += x * toLeft; right += x * toRight;
                }
                for (int l = block.Bed; l < block.Lanes; l++) {
                    var m = motion[l]; var ring = history[l];
                    float gain = m.Gain.At(frame);
                    float x = block.Pcm[f * block.Lanes + l] / 8388608f * gain;
                    ring[(int)(frame & 63)] = x;
                    if (x == 0 && gain == 0) continue; // the ring still advances; a silent object adds nothing
                    float r = m.Right.At(frame), front = m.Front.At(frame);
                    float angle = (r + 1f) * (float)(Math.PI / 4);
                    float gl = (float)Math.Cos(angle), gr = (float)Math.Sin(angle);
                    // Behind the listener the level falls by up to 3 dB; a two-speaker mix has no real rear cue.
                    float rear = 1f - 0.2929f * Math.Max(0f, -front);
                    float xl = x, xr = x;
                    if (output == ObjectOutput.Headphones) {
                        // Parametric ITD: the far ear hears the object up to MaxDelay samples later.
                        float d = Math.Abs(r) * MaxDelay;
                        float delayed = Delayed(ring, frame, d);
                        if (r > 0) xl = delayed; else xr = delayed;
                    }
                    left += xl * gl * rear; right += xr * gr * rear;
                }
                result[f * 2] = left; result[f * 2 + 1] = right;
                if (!float.IsFinite(left) || !float.IsFinite(right)) throw new FormatException("Rendered sample is not finite.");
                Peak = Math.Max(Peak, Math.Max(Math.Abs(left), Math.Abs(right)));
            }
            next = block.Start + (ulong)block.Frames;
            FramesRendered += block.Frames;
            return result;
        }

        static float Delayed(float[] ring, ulong frame, float delay) {
            int whole = (int)delay; float frac = delay - whole;
            float a = ring[(int)((frame - (ulong)whole) & 63)], b = ring[(int)((frame - (ulong)whole - 1) & 63)];
            return a + (b - a) * frac;
        }

        // Fold gains for the 17 labels in Streaming/SpeakerObjectRenderer.swift: L R C LFE Ls Rs Lrs Rrs TFL TFR TML TMR TRL TRR Lw Rw LFE2.
        internal static void BedGains(int label, out float left, out float right) {
            const float c = 0.70710678f, h = 0.5f;
            left = right = 0;
            switch (label) {
                case 0: left = 1; break;
                case 1: right = 1; break;
                case 2: left = right = c; break;
                case 4: left = c; break;
                case 5: right = c; break;
                case 6: left = h; break;
                case 7: right = h; break;
                case 8: case 10: case 12: left = h; break;
                case 9: case 11: case 13: right = h; break;
                case 14: left = c; break;
                case 15: right = c; break;
                // 3 and 16 are LFE: omitted from the stereo fold.
            }
        }

        // Linear ramp toward a target, in absolute source frames.
        struct Ramp {
            float from, to; ulong start, end;
            internal Ramp(float value) { from = to = value; start = end = 0; }
            internal float At(ulong frame) { return frame >= end || frame < start ? to : from + (to - from) * (float)(frame - start) / (float)(end - start); }
            internal void Set(float target, ulong frame, int ramp) { from = At(frame); to = target; start = frame; end = frame + (ulong)ramp; }
        }

        // Gain starts silent until the first gain event, as in the Mac renderer; front starts at +1 (straight ahead).
        sealed class Motion {
            internal Ramp Right = new Ramp(0), Front = new Ramp(1), Up = new Ramp(0), Gain = new Ramp(0);
            internal void Set(ObjectEvent e) {
                Right.Set(e.Right, e.Frame, e.Ramp); Front.Set(e.Front, e.Frame, e.Ramp); Up.Set(e.Up, e.Frame, e.Ramp);
                Gain.Set(e.GainDb == -128 ? 0f : (float)Math.Pow(10, e.GainDb / 20.0), e.Frame, e.Ramp);
            }
        }
    }
}
