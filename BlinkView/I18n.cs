using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace BlinkView {
    sealed class LangOption {
        public string Code;
        public string Name;
        public override string ToString() { return Name; }
    }

    static class I18n {
        static Dictionary<string, string> active = new Dictionary<string, string>(StringComparer.Ordinal);
        static Dictionary<string, string> fallbackEn = new Dictionary<string, string>(StringComparer.Ordinal);
        public static string RequestedCode { get; private set; }
        public static string CurrentCode { get; private set; }

        static I18n() {
            RequestedCode = "auto";
            CurrentCode = "zh-TW";
        }

        public static string LangDir {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lang"); }
        }

        public static string AppName {
            get { return T("閃視 BlinkView"); }
        }

        public static bool IsRtl {
            get { return String.Equals(CurrentCode, "ar", StringComparison.OrdinalIgnoreCase); }
        }

        static readonly string[] languageOrder = { "zh-TW", "en", "zh-CN", "ja", "ko", "es", "fr", "de", "pt", "ru", "id", "hi", "ar", "bn", "th", "vi", "it", "tr" };

        public static string ResolveAuto() {
            string name = CultureInfo.CurrentUICulture.Name ?? "";
            if (name.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("zh-MO", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase)) return "zh-TW";
            if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
            string language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return Array.Find(languageOrder, code => code.Equals(language, StringComparison.OrdinalIgnoreCase)) ?? "en";
        }

        static Dictionary<string, string> ReadJson(string file) {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!File.Exists(file)) return dict;
            try {
                string text = File.ReadAllText(file, Encoding.UTF8);
                var ser = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
                var raw = ser.Deserialize<Dictionary<string, object>>(text);
                if (raw != null) {
                    foreach (var kv in raw)
                        if (kv.Value != null) dict[kv.Key] = Convert.ToString(kv.Value, CultureInfo.InvariantCulture);
                }
            } catch { }
            return dict;
        }

        public static void Load(string code) {
            LoadWithDefault(code,null);
        }
        internal static void LoadWithDefault(string code,string autoLanguage) {
            RequestedCode = String.IsNullOrWhiteSpace(code) ? "auto" : code.Trim();
            string resolved = RequestedCode.Equals("auto", StringComparison.OrdinalIgnoreCase) ? (autoLanguage ?? ResolveAuto()) : RequestedCode;
            string dir = LangDir;
            string enPath = Path.Combine(dir, "en.json");
            fallbackEn = ReadJson(enPath);
            string targetPath = Path.Combine(dir, resolved + ".json");
            if (!File.Exists(targetPath) && resolved.IndexOf('-') > 0) {
                string shortCode = resolved.Substring(0, resolved.IndexOf('-'));
                string alt = Path.Combine(dir, shortCode + ".json");
                if (File.Exists(alt)) { resolved = shortCode; targetPath = alt; }
            }
            if (File.Exists(targetPath)) {
                CurrentCode = resolved;
                active = ReadJson(targetPath);
            } else {
                CurrentCode = "zh-TW";
                active = new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }

        public static LangOption[] AvailableLanguages() {
            var list = new List<LangOption> {
                new LangOption { Code = "auto", Name = T("自動偵測系統語系") }
            };
            string dir = LangDir;
            if (!Directory.Exists(dir)) return list.ToArray();
            var found = new List<LangOption>();
            foreach (string file in Directory.GetFiles(dir, "*.json")) {
                string code = Path.GetFileNameWithoutExtension(file);
                var d = ReadJson(file);
                string label;
                if (!d.TryGetValue("_name", out label) || String.IsNullOrWhiteSpace(label)) label = code;
                found.Add(new LangOption { Code = code, Name = label + " (" + code + ")" });
            }
            found.Sort((a, b) => {
                int ia = Array.FindIndex(languageOrder, p => p.Equals(a.Code, StringComparison.OrdinalIgnoreCase));
                int ib = Array.FindIndex(languageOrder, p => p.Equals(b.Code, StringComparison.OrdinalIgnoreCase));
                if (ia < 0) ia = 999;
                if (ib < 0) ib = 999;
                return ia != ib ? ia.CompareTo(ib) : String.Compare(a.Code, b.Code, StringComparison.OrdinalIgnoreCase);
            });
            list.AddRange(found);
            return list.ToArray();
        }

        public static string T(string zhTw) {
            if (String.IsNullOrEmpty(zhTw)) return zhTw;
            string val;
            if (active.TryGetValue(zhTw, out val) && !String.IsNullOrEmpty(val)) return val;
            if (!CurrentCode.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) &&
                fallbackEn.TryGetValue(zhTw, out val) && !String.IsNullOrEmpty(val)) return val;
            return zhTw;
        }

        public static string F(string zhTwTemplate, params object[] args) {
            return String.Format(T(zhTwTemplate), args);
        }
    }
}
