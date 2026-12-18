using System;
using System.Linq;
using System.Collections.Generic;
using SharpDX;
namespace BlinkView {
    static class NisAdapterOrder {
        public static IEnumerable<T> Sort<T>(IEnumerable<T> choices,Func<T,bool> nvidia,Func<T,PointerSize> memory) {
            // PointerSize does not implement IComparable. Convert BEFORE passing a key to LINQ.
            return choices.OrderByDescending(nvidia).ThenByDescending(a=>(long)memory(a));
        }
    }
}
