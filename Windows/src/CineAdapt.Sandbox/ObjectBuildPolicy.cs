using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace CineAdapt.Windows {
    internal sealed class ObjectBuildPolicy {
        internal readonly string Root = Path.Combine(Runtime.Root, "objects");
        internal Dictionary<string, string> Environment() {
            string compiler = Path.Combine(Root, "toolchain", "bin");
            string microsoft = Path.Combine(Root, "microsoft");
            return new Dictionary<string, string> {
                {"CARGO_HOME",Path.Combine(Root,"cargo-home")},{"CARGO_TARGET_DIR",Path.Combine(Root,"target")},{"CARGO_NET_OFFLINE","true"},
                {"RUSTC",Path.Combine(compiler,"rustc.exe")},{"RUSTDOC",Path.Combine(compiler,"rustdoc.exe")},
                {"CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_LINKER",Path.Combine(microsoft,"bin","link.exe")},
                {"PATH",compiler+";"+Path.Combine(microsoft,"bin")+";"+System.Environment.GetFolderPath(System.Environment.SpecialFolder.System)},
                {"LIB",Path.Combine(microsoft,"vc-lib")+";"+Path.Combine(microsoft,"um-lib")+";"+Path.Combine(microsoft,"ucrt-lib")},
                {"TEMP",Path.Combine(Root,"tmp")},{"TMP",Path.Combine(Root,"tmp")},{"CARGO_BUILD_TARGET","x86_64-pc-windows-msvc"}
            };
        }
    }
}
