# Shared by the local app build and codec fixture generators.
ffmpeg_version=9.0.2
ffmpeg_digest=8c3850283eb25fa026482078a04051e0be17347b09ef81a0849bec15a96e002e
ffmpeg_recipe=4
cineadapt_min_macos=13.0

ffmpeg_cache_tag() {
    if [[ "$1" == "$(/usr/bin/uname -m)" ]]; then
        printf '%s\n' "$ffmpeg_recipe"
    else
        printf '%s-%s\n' "$ffmpeg_recipe" "$1"
    fi
}
