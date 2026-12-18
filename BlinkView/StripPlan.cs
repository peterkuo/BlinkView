using System;
using System.Collections.Generic;

namespace BlinkView {
    // Pure layout and virtualization math for Webtoon / Vertical Continuous Strip Mode.
    // Strictly C# 5 compatible and zero WPF dependency so it can be verified directly in unit tests.
    sealed class StripPlan {
        public const double PageScrollFactor = 0.95;
        public const bool DefaultSmoothScroll = false;

        public static double PageScrollStep(double viewportHeight) {
            double vh = Math.Max(0.0, Double.IsNaN(viewportHeight) || Double.IsInfinity(viewportHeight) ? 0.0 : viewportHeight);
            return Math.Max(160.0, vh * PageScrollFactor);
        }

        const double DefaultFallbackAspect = 1.4;
        const double MinFallbackAspect = 0.5;
        const double MaxFallbackAspect = 4.0;
        const double MinItemAspect = 0.05;
        const double MaxItemAspect = 1000.0;

        int count;
        double stripWidth = 800.0;
        double fallbackAspect = DefaultFallbackAspect;
        double[] aspects = new double[0];
        double[] pixelWidths = new double[0], pixelHeights = new double[0];
        double pixelScale, fallbackPixelWidth, knownWidthSum, referencePixelWidth;
        double[] heights = new double[0];
        double[] tops = new double[1];
        int knownCount;
        double knownAspectSum;
        bool dirty = true;

        public int Count { get { return count; } }
        public double StripWidth { get { return stripWidth; } }
        public double FallbackAspect { get { return fallbackAspect; } }

        public void Reset(int itemCount, double width) {
            count = Math.Max(0, itemCount);
            stripWidth = Math.Max(1.0, Double.IsNaN(width) || Double.IsInfinity(width) ? 800.0 : width);
            fallbackAspect = DefaultFallbackAspect;
            aspects = new double[count];
            pixelWidths = new double[count];pixelHeights = new double[count];
            pixelScale=0.0;fallbackPixelWidth=knownWidthSum=referencePixelWidth=0.0;
            heights = new double[count];
            tops = new double[count + 1];
            knownCount = 0;
            knownAspectSum = 0.0;
            dirty = true;
        }

        double ComputeHeight(int index) {
            if(pixelScale>0.0 && pixelHeights[index]>0.0) {
                double width=pixelWidths[index];
                double height=pixelHeights[index]*pixelScale;
                if(referencePixelWidth>0.0)height*=DisplayPixelWidth(width)/width;
                return Math.Max(0.000001,height);
            }
            double aspect = (index >= 0 && index < count && aspects[index] > 0.0) ? aspects[index] : fallbackAspect;
            return Math.Max(1.0, Math.Round(WidthOf(index) * aspect));
        }

        public double PixelWidthOf(int index) { return index>=0 && index<count?pixelWidths[index]:0.0; }
        public double PixelHeightOf(int index) { return index>=0 && index<count?pixelHeights[index]:0.0; }

        double DisplayPixelWidth(double width) {
            if(referencePixelWidth<=0.0)return width;
            return width<=0.0||Math.Abs(width-referencePixelWidth)*10.0>referencePixelWidth?referencePixelWidth:width;
        }

        public double WidthOf(int index) {
            if(pixelScale<=0.0) return stripWidth;
            double width=PixelWidthOf(index);
            if(width<=0.0) width=referencePixelWidth>0.0?referencePixelWidth:fallbackPixelWidth;
            width=DisplayPixelWidth(width);
            return width>0.0?Math.Max(0.000001,width*pixelScale):stripWidth;
        }

        void EnsureLayout() {
            if (!dirty) return;
            tops[0] = 0.0;
            for (int i = 0; i < count; i++) {
                double h = ComputeHeight(i);
                heights[i] = h;
                tops[i + 1] = tops[i] + h;
            }
            dirty = false;
        }

        // Copy only the page boundaries when a drag starts. Images may refine the live layout meanwhile.
        public double[] SnapshotPageTops() {
            EnsureLayout();
            return (double[])tops.Clone();
        }

        public double TotalHeight {
            get {
                EnsureLayout();
                return count == 0 ? 0.0 : tops[count];
            }
        }

        public double MaxScroll(double viewportHeight) {
            double vh = Math.Max(0.0, Double.IsNaN(viewportHeight) || Double.IsInfinity(viewportHeight) ? 0.0 : viewportHeight);
            return Math.Max(0.0, TotalHeight - vh);
        }

        public double ClampScroll(double scrollY, double viewportHeight) {
            if (Double.IsNaN(scrollY) || Double.IsInfinity(scrollY) || scrollY <= 0.0) return 0.0;
            double max = MaxScroll(viewportHeight);
            return scrollY > max ? max : scrollY;
        }

        public static double PageCenter(double displayedSize,double pan) {
            return displayedSize>0.0?Math.Max(0.0,Math.Min(1.0,0.5-pan/displayedSize)):0.5;
        }

        public static double PanForPageCenter(double center,double displayedSize,double viewportSize) {
            double limit=Math.Max(0.0,(displayedSize-viewportSize)*0.5);
            return Math.Max(-limit,Math.Min(limit,(0.5-center)*displayedSize));
        }

        public double ScrollForPageCenter(int index,double center,double viewportHeight) {
            double height=HeightOf(index);
            double pan=PanForPageCenter(center,height,viewportHeight);
            return ClampScroll(TopOf(index)+Math.Max(0.0,(height-viewportHeight)*0.5)-pan,viewportHeight);
        }

        public double TopOf(int index) {
            EnsureLayout();
            if (count == 0 || index <= 0) return 0.0;
            if (index >= count) return tops[count];
            return tops[index];
        }

        public double HeightOf(int index) {
            EnsureLayout();
            if (index < 0 || index >= count) return 0.0;
            return heights[index];
        }

        public bool HasKnownAspect(int index) {
            return index >= 0 && index < count && aspects[index] > 0.0;
        }

        public int FindIndexAtY(double y) {
            if (count == 0) return -1;
            EnsureLayout();
            if (Double.IsNaN(y) || y <= 0.0) return 0;
            if (y >= tops[count]) return count - 1;
            int lo = 0, hi = count - 1;
            while (lo <= hi) {
                int mid = lo + ((hi - lo) >> 1);
                if (y < tops[mid]) {
                    hi = mid - 1;
                } else if (y >= tops[mid + 1]) {
                    lo = mid + 1;
                } else {
                    return mid;
                }
            }
            return Math.Max(0, Math.Min(count - 1, lo));
        }

        public bool VisibleRange(double scrollY, double viewportHeight, double overscanPx, out int first, out int last) {
            if (count == 0 || Double.IsNaN(viewportHeight) || viewportHeight <= 0.0) {
                first = -1;
                last = -1;
                return false;
            }
            EnsureLayout();
            double over = Math.Max(0.0, Double.IsNaN(overscanPx) ? 0.0 : overscanPx);
            double clamped = ClampScroll(scrollY, viewportHeight);
            double minY = Math.Max(0.0, clamped - over);
            double maxY = Math.Min(tops[count], clamped + viewportHeight + over);
            first = FindIndexAtY(minY);
            last = FindIndexAtY(Math.Max(minY, maxY - 0.001));
            if (first < 0) first = 0;
            if (last >= count) last = count - 1;
            if (last < first) last = first;
            return true;
        }

        public int CurrentIndex(double scrollY, double viewportHeight) {
            if (count == 0) return -1;
            if (count == 1) return 0;
            EnsureLayout();
            double clamped = ClampScroll(scrollY, viewportHeight);
            double center=clamped+Math.Max(0,Double.IsNaN(viewportHeight)?0:viewportHeight)*0.5;
            int at=FindIndexAtY(center);
            return at>0&&center==tops[at]?at-1:at;
        }

        public bool UpdateAspect(int index, double pixelWidth, double pixelHeight, ref double scrollY, double viewportHeight) {
            if (index < 0 || index >= count || pixelWidth <= 0.0 || pixelHeight <= 0.0) return false;
            if (Double.IsNaN(pixelWidth) || Double.IsNaN(pixelHeight) || Double.IsInfinity(pixelWidth) || Double.IsInfinity(pixelHeight)) return false;
            double nextAspect = Math.Max(MinItemAspect, Math.Min(MaxItemAspect, pixelHeight / pixelWidth));
            if (aspects[index] > 0.0 && Math.Abs(aspects[index] - nextAspect) < 0.0005 &&
                pixelWidths[index]==pixelWidth && pixelHeights[index]==pixelHeight) return false;

            EnsureLayout();
            bool atTop = scrollY <= 0.5;
            int anchorIdx = atTop ? 0 : FindIndexAtY(scrollY);
            double anchorOffset = atTop ? 0.0 : (scrollY - tops[anchorIdx]);
            double anchorFrac = (!atTop && heights[anchorIdx] > 0.0) ? Math.Max(0.0, Math.Min(1.0, anchorOffset / heights[anchorIdx])) : 0.0;

            bool wasUnknown = aspects[index] <= 0.0;
            double oldHeight = heights[index];
            double oldWidth = WidthOf(index);
            aspects[index] = nextAspect;
            double previousWidth=pixelWidths[index];
            pixelWidths[index]=pixelWidth;pixelHeights[index]=pixelHeight;
            if (wasUnknown) {
                knownCount++;
                knownAspectSum += Math.Max(MinFallbackAspect, Math.Min(MaxFallbackAspect, nextAspect));
                knownWidthSum+=pixelWidth;
                if (knownCount <= 24) {
                    fallbackAspect = Math.Max(MinFallbackAspect, Math.Min(MaxFallbackAspect, knownAspectSum / knownCount));
                    fallbackPixelWidth=knownWidthSum/knownCount;
                }
            } else if(knownCount<=24) {
                knownWidthSum+=pixelWidth-previousWidth;
                fallbackPixelWidth=knownWidthSum/knownCount;
            }

            dirty = true;
            EnsureLayout();

            if (atTop) {
                scrollY = 0.0;
            } else if (index == anchorIdx) {
                scrollY = ClampScroll(tops[anchorIdx] + anchorFrac * heights[anchorIdx], viewportHeight);
            } else {
                scrollY = ClampScroll(tops[anchorIdx] + anchorOffset, viewportHeight);
            }
            return Math.Abs(heights[index] - oldHeight) >= 0.5 || Math.Abs(WidthOf(index)-oldWidth)>=0.5 || wasUnknown;
        }

        public double SetWidth(double newStripWidth, double currentScrollY, double viewportHeight) {
            return SetLayout(newStripWidth,pixelScale,currentScrollY,viewportHeight,referencePixelWidth);
        }

        // scale=0: fit every page to the viewport; scale>0: image pixels to DIPs.
        public double SetLayout(double newStripWidth,double scale,double currentScrollY,double viewportHeight,double widthReference=0.0) {
            double clampedW = Math.Max(1.0, Double.IsNaN(newStripWidth) || Double.IsInfinity(newStripWidth) ? stripWidth : newStripWidth);
            double clampedScale=Double.IsNaN(scale)||Double.IsInfinity(scale)||scale<0.0?pixelScale:scale;
            double nextReference=clampedScale>0.0&&widthReference>0.0&&!Double.IsInfinity(widthReference)?widthReference:0.0;
            if (count == 0) {
                stripWidth = clampedW;
                pixelScale=clampedScale;
                referencePixelWidth=nextReference;
                dirty = true;
                return 0.0;
            }
            EnsureLayout();
            if (Math.Abs(clampedW - stripWidth) < 0.01 && Math.Abs(clampedScale-pixelScale)<1e-12&&nextReference==referencePixelWidth) {
                return ClampScroll(currentScrollY, viewportHeight);
            }
            double vh = Math.Max(0.0, Double.IsNaN(viewportHeight) ? 0.0 : viewportHeight);
            if (currentScrollY <= 0.5) {
                stripWidth = clampedW;
                pixelScale=clampedScale;
                referencePixelWidth=nextReference;
                dirty = true;
                EnsureLayout();
                return 0.0;
            }
            double centerY = currentScrollY + vh * 0.5;
            int anchorIdx = FindIndexAtY(centerY);
            double frac = heights[anchorIdx] > 0.0 ? Math.Max(0.0, Math.Min(1.0, (centerY - tops[anchorIdx]) / heights[anchorIdx])) : 0.0;
            stripWidth = clampedW;
            pixelScale=clampedScale;
            referencePixelWidth=nextReference;
            dirty = true;
            EnsureLayout();
            double newCenterY = tops[anchorIdx] + frac * heights[anchorIdx];
            return ClampScroll(newCenterY - vh * 0.5, vh);
        }

        public static int[] PrefetchIndices(int firstVisible, int lastVisible, int count, int direction, int ahead, int behind) {
            if (count <= 0) return new int[0];
            int f = Math.Max(0, Math.Min(count - 1, firstVisible));
            int l = Math.Max(f, Math.Min(count - 1, lastVisible));
            int forwardBudget = Math.Max(0, direction >= 0 ? ahead : behind);
            int backwardBudget = Math.Max(0, direction >= 0 ? behind : ahead);
            var list = new List<int>(forwardBudget + backwardBudget);
            if (direction >= 0) {
                for (int i = 1; i <= forwardBudget && l + i < count; i++) list.Add(l + i);
                for (int i = 1; i <= backwardBudget && f - i >= 0; i++) list.Add(f - i);
            } else {
                for (int i = 1; i <= backwardBudget && f - i >= 0; i++) list.Add(f - i);
                for (int i = 1; i <= forwardBudget && l + i < count; i++) list.Add(l + i);
            }
            return list.ToArray();
        }
    }
}
