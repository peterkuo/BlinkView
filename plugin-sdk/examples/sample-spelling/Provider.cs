using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Samples {
    public static class spelling {
        public static string ConvertPage(int option,string text,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            return text.Replace("Alpha","Bravo");
        }
    }
}
