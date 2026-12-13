namespace CineAdapt.Windows {
    internal sealed class TrackChoice {
        // Keys: "|" separated badge keys shown before the label (audio tracks). Tip: full detail for the tooltip.
        public object Id { get; set; } public string Label { get; set; } public string Keys { get; set; } public string Tip { get; set; }
        public override string ToString() {
            return Label;
        }
    }
}
