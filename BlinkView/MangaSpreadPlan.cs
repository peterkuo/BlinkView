using System;

namespace BlinkView {
    struct SpreadSlotLayout {
        public int Slot0Column;
        public int Slot0ColumnSpan;
        public int Slot0HorizontalAlign;
        public bool Slot1Visible;
        public int Slot1Column;
        public int Slot1HorizontalAlign;
        public bool SeamlessCenter;
    }

    // Pure layout and stepping math for 2x1 Manga / Comic Seamless Spread Mode.
    // Strictly C# 5 compatible and zero WPF dependency so it can be verified directly in unit tests.
    static class MangaSpreadPlan {
        public const double WideAspectThreshold = 1.05;

        public static bool IsWide(int width, int height) {
            return width > 0 && height > 0 && width > height * WideAspectThreshold;
        }

        // 2 = spread start, 0 = second half, 1 = standalone. Reading direction
        // in the document determines grouping, not the user's screen placement.
        internal static byte[] Bind(byte[] sides,bool rtl) {
            if(sides==null)return null;
            var groups=new byte[sides.Length];
            for(int i=0;i<sides.Length;) {
                bool pair=i+1<sides.Length&&(sides[i]==(rtl?2:1)&&sides[i+1]==(rtl?1:2)||
                    sides[i]==0&&sides[i+1]==0);
                groups[i]=(byte)(pair?2:1);
                i+=groups[i];
            }
            return groups;
        }

        public static int SpreadCount(int start, int baseCount, Func<int, bool> isWide, bool soloWide) {
            if (baseCount <= 0) return 0;
            if (!soloWide || baseCount == 1 || isWide == null) return baseCount;
            if (isWide(start) || isWide(start + 1)) return 1;
            return 2;
        }

        public static int PreviousStart(int start, Func<int, bool> isWide, Func<int, int, bool> sameGroup, bool soloWide) {
            if (start <= 0) return -1;
            int prev1 = start - 1;
            int prev2 = start - 2;
            bool canPairPrev = prev2 >= 0 && (sameGroup == null || sameGroup(prev2, prev1));
            if (!soloWide || isWide == null) {
                return canPairPrev ? prev2 : prev1;
            }
            if (isWide(prev1)) return prev1;
            if (canPairPrev && !isWide(prev2)) return prev2;
            return prev1;
        }

        public static SpreadSlotLayout ComputeLayout(bool mangaSpread, bool mangaRtl, bool isSoloWide) {
            var layout = new SpreadSlotLayout();
            if (!mangaSpread && !isSoloWide) {
                layout.Slot0Column = mangaRtl ? 1 : 0;
                layout.Slot0ColumnSpan = 1;
                layout.Slot0HorizontalAlign = 0;
                layout.Slot1Visible = true;
                layout.Slot1Column = mangaRtl ? 0 : 1;
                layout.Slot1HorizontalAlign = 0;
                layout.SeamlessCenter = false;
                return layout;
            }
            if (isSoloWide) {
                layout.Slot0Column = 0;
                layout.Slot0ColumnSpan = 2;
                layout.Slot0HorizontalAlign = 0;
                layout.Slot1Visible = false;
                layout.Slot1Column = 1;
                layout.Slot1HorizontalAlign = 0;
                layout.SeamlessCenter = false;
                return layout;
            }
            layout.Slot0ColumnSpan = 1;
            layout.Slot1Visible = true;
            layout.SeamlessCenter = true;
            if (mangaRtl) {
                // Right page first: [slot 1 (left, align right) | slot 0 (right, align left)]
                layout.Slot0Column = 1;
                layout.Slot0HorizontalAlign = -1;
                layout.Slot1Column = 0;
                layout.Slot1HorizontalAlign = 1;
            } else {
                // Left page first: [slot 0 (left, align right) | slot 1 (right, align left)]
                layout.Slot0Column = 0;
                layout.Slot0HorizontalAlign = 1;
                layout.Slot1Column = 1;
                layout.Slot1HorizontalAlign = -1;
            }
            return layout;
        }
    }
}
