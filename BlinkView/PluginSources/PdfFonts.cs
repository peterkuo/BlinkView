using System;
using System.Linq;
using System.Windows.Media;

namespace BlinkViewPlugins {
    public static class FontPicker {
        public static string[] FamilyNames() {
            return Fonts.SystemFontFamilies.Select(family=>family.Source).Distinct().OrderBy(name=>name).ToArray();
        }
    }
}
