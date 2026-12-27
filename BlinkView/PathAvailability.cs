using System;
using System.IO;

namespace BlinkView {
    enum PathState { Present, Missing, Unavailable }
    enum AvailabilityKind { LocalReady, CloudPlaceholder, AttributeError }

    static class PathAvailability {
        const FileAttributes CloudFlags=FileAttributes.Offline|(FileAttributes)0x40000|(FileAttributes)0x400000;

        internal static AvailabilityKind Classify(FileAttributes attributes) {
            return (attributes&CloudFlags)!=0?AvailabilityKind.CloudPlaceholder:AvailabilityKind.LocalReady;
        }

        public static PathState Probe(string path) {
            try {
                if(ArchiveSource.IsEntry(path)) {
                    File.GetAttributes(ArchiveSource.Container(path));
                    if(ArchiveSource.CheckPreload(path,System.Threading.CancellationToken.None)!=PreloadDecision.AllowLocal)return PathState.Unavailable;
                    return ArchiveSource.Exists(path)?PathState.Present:PathState.Unavailable;
                }
                File.GetAttributes(path);
                return PathState.Present;
            }
            catch(FileNotFoundException) { return ParentAccessible(path)?PathState.Missing:PathState.Unavailable; }
            catch(DirectoryNotFoundException) { return ParentAccessible(path)?PathState.Missing:PathState.Unavailable; }
            catch { return PathState.Unavailable; }
        }

        static bool ParentAccessible(string path) {
            try { return (File.GetAttributes(Path.GetDirectoryName(Path.GetFullPath(path)))&FileAttributes.Directory)!=0; }
            catch { return false; }
        }

        public static bool Missing(string path) { return Probe(path)==PathState.Missing; }

        // An archive entry has the same root as its container. Don't open the
        // archive (or probe a UNC directory) just to classify the drive.
        internal static DriveType Storage(string path) {
            try {
                if(path.StartsWith(@"\\",StringComparison.Ordinal)||path.StartsWith("//",StringComparison.Ordinal))
                    return DriveType.Network;
                return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))).DriveType;
            } catch { return DriveType.Unknown; }
        }

        internal static bool Remote(DriveType type) {
            return type!=DriveType.Fixed&&type!=DriveType.Ram;
        }
        public static bool Remote(string path) {return Remote(Storage(path));}

        public static AvailabilityKind Inspect(string path,out string error) {
            error="";
            try {
                // RECALL_ON_OPEN is only reported in directory enumeration data.
                // .NET Framework creates FileInfo from WIN32_FIND_DATA. Query the
                // exact leaf and use those attributes without opening the file.
                string target=Path.GetFullPath(ArchiveSource.Container(path));
                string name=Path.GetFileName(target);
                if(!String.IsNullOrEmpty(name)&&name.IndexOfAny(new[]{'*','?'})<0) {
                    var directory=new DirectoryInfo(Path.GetDirectoryName(target));
                    foreach(var file in directory.EnumerateFiles(name,SearchOption.TopDirectoryOnly))
                        if(String.Equals(name,file.Name,StringComparison.OrdinalIgnoreCase))return Classify(file.Attributes);
                }
                return AvailabilityKind.AttributeError;
            } catch(Exception ex) {
                error=ex.GetBaseException().GetType().Name;
                return AvailabilityKind.AttributeError;
            }
        }

        public static bool Placeholder(string path) {
            string ignored;
            return Inspect(path,out ignored)!=AvailabilityKind.LocalReady;
        }

        internal static bool IsReadFailure(Exception error) {
            for(var e=error;e!=null;e=e.InnerException)
                if(e is IOException||e is UnauthorizedAccessException)return true;
            return false;
        }
    }

    enum PreloadDecision { AllowLocal, SkipCloudDisabled, SkipAttributeError }

    // Only an actual display request may recall a file. The legacy preference
    // was enabled by default and cannot establish intent to download.
    static class CloudPreloadPolicy {
        public static PreloadDecision Evaluate(AvailabilityKind kind) {
            if(kind==AvailabilityKind.LocalReady)return PreloadDecision.AllowLocal;
            return kind==AvailabilityKind.CloudPlaceholder?PreloadDecision.SkipCloudDisabled:PreloadDecision.SkipAttributeError;
        }

        public static string ReasonLabel(PreloadDecision decision) {
            switch(decision) {
                case PreloadDecision.SkipCloudDisabled: return "雲端預載已關閉";
                case PreloadDecision.SkipAttributeError: return "屬性讀取失敗";
                default: return "";
            }
        }
    }
}
