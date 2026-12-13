namespace CineAdapt.Windows {
    // One line of status for a movie, shared by the library card and the playback panel.
    internal static class FamilyModeStatus {
        internal static string Describe(Movie movie) {
            if (movie == null) return "";
            var store = SkipStore.Shared;
            var list = store.Ranges(movie.Path, movie.Bytes);
            if (list.Count == 0) return "No scenes to skip in this movie";
            return SkipRanges.Summary(list) + (store.Enabled ? " · skipped" : " · Family mode is off, they play");
        }
    }
}
