using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;

namespace CineAdapt.Core {
    internal sealed class Movie {
        internal string Path; internal string Name; internal long Bytes;
        public override string ToString() {
            return Name;
        }
    }

    internal static class Library {
        internal static List<Movie> Scan(string folder) {
            string full = Path.GetFullPath(folder);
            if (full.StartsWith(@"\\") || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Choose a local folder, not a link or network share.");
            var result = new List<Movie>();
            int entries = 0;
            foreach (string path in Directory.EnumerateFiles(full, "*", SearchOption.TopDirectoryOnly)) {
                if (++entries > 50000)
                    break;
                var file = new FileInfo(path);
                if ((file.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0 || !file.Extension.Equals(".mkv", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (result.Count == 5000)
                    break;
                result.Add(new Movie { Path = file.FullName, Name = System.IO.Path.GetFileNameWithoutExtension(file.Name), Bytes = file.Length });
            }
            return result.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }
}
