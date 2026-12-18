using System;
using System.IO;

namespace BlinkView {
    enum PathState { Present, Missing, Unavailable }
    enum AvailabilityKind { LocalReady, CloudPlaceholder, AttributeError }

    static class PathAvailability {
        const long CloudFlags=0x1000L|0x40000L|0x400000L; // Offline | RecallOnOpen | RecallOnDataAccess

        public static PathState Probe(string path) {
            try {
                if(ArchiveSource.IsEntry(path)) {
                    File.GetAttributes(ArchiveSource.Container(path));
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

        public static bool Remote(string path) {
            path=ArchiveSource.Container(path);
            try {
                if(path.StartsWith(@"\\"))return true;
                var type=new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))).DriveType;
                return type==DriveType.Network||type==DriveType.Removable||type==DriveType.CDRom;
            } catch { return true; }
        }

        public static AvailabilityKind Inspect(string path,out string error) {
            error="";
            string target=ArchiveSource.Container(path);
            try {
                long flags=(long)File.GetAttributes(target);
                return (flags&CloudFlags)!=0?AvailabilityKind.CloudPlaceholder:AvailabilityKind.LocalReady;
            } catch(Exception ex) {
                error=ex.GetBaseException().Message;
                return AvailabilityKind.AttributeError;
            }
        }

        public static bool Placeholder(string path) {
            string ignored;
            return Inspect(path,out ignored)!=AvailabilityKind.LocalReady;
        }

        public static bool CanPreload(bool placeholder,int rank) { return !placeholder; }
        public static bool AllowPreload(string path,int rank) { return CanPreload(Placeholder(path),rank); }
    }

    enum PreloadDecision { AllowLocal, AllowCloudNext, SkipCloudDisabled, SkipCloudNotNext, SkipCloudBusy, SkipAttributeError }

    // Enforces v0.64 cloud preload policy:
    // - Local / hydrated files always follow normal multi-worker preload.
    // - Cloud placeholders are preloaded ONLY if enabled, ONLY for the single designated directional next target
    //   (next photo in single view, or first online photo on next page in grid view after visible page is ready),
    //   and at most 1 concurrent background cloud download at a time.
    // - Attribute read failures are separated from known cloud placeholders.
    static class CloudPreloadPolicy {
        public static PreloadDecision Evaluate(AvailabilityKind kind,bool preloadNextCloud,bool isDirectionalCloudCandidate,int activeCloudDownloads) {
            if(kind==AvailabilityKind.LocalReady)return PreloadDecision.AllowLocal;
            if(kind==AvailabilityKind.AttributeError)return PreloadDecision.SkipAttributeError;
            if(!preloadNextCloud)return PreloadDecision.SkipCloudDisabled;
            if(!isDirectionalCloudCandidate)return PreloadDecision.SkipCloudNotNext;
            if(activeCloudDownloads>=1)return PreloadDecision.SkipCloudBusy;
            return PreloadDecision.AllowCloudNext;
        }

        public static string ReasonLabel(PreloadDecision decision,string attrError) {
            switch(decision) {
                case PreloadDecision.SkipCloudDisabled: return "雲端預載已關閉";
                case PreloadDecision.SkipCloudNotNext: return "非瀏覽方向下一張雲端檔";
                case PreloadDecision.SkipCloudBusy: return "已有背景雲端下載進行中";
                case PreloadDecision.SkipAttributeError: return "屬性讀取失敗"+(String.IsNullOrEmpty(attrError)?"":"："+attrError);
                default: return "";
            }
        }
    }
}
