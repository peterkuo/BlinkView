using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Samples {
    public static class lookup {
        public static string BuildWebUrl(string target,string text) {
            return "https://en.wiktionary.org/w/index.php?search="+Uri.EscapeDataString(text??"")+"&uselang="+Uri.EscapeDataString(target);
        }
    }
}
