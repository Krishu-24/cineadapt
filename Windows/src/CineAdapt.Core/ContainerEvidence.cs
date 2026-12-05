using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;

namespace CineAdapt.Core {
    internal sealed class ContainerEvidence {
        internal bool SegmentSizeKnown, Incomplete; internal long FileBytes, DeclaredEnd; internal double IndexedSeconds;
        internal string Summary {
            get {
                return Incomplete ? "Incomplete MKV: declared segment extends beyond the available file. Seeking is limited to observed media." : SegmentSizeKnown ? "Declared MKV segment fits the file; frame completeness remains unverified." : "Container completeness unknown (no bounded segment size).";
            }
        }
    }
}
