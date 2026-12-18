using System;using System.Linq;using System.Collections.Generic;
namespace BlinkView {
 // One outstanding page, then a render opportunity and a subsequent dispatcher turn. No queued key repeats.
 sealed class RandomPlayback {
  bool held;int shownVersion=-1;long shownAt;
  public void Start(){held=true;}
  public void Stop(){held=false;shownVersion=-1;}
  public void Rendered(int version,bool settled,long now) {if(!held) return;if(!settled) {shownVersion=-1;return;}if(shownVersion!=version) {shownVersion=version;shownAt=now;}}
  public bool TryAdvance(int version,long now) {if(!held||shownVersion!=version||now<=shownAt) return false;shownVersion=-1;return true;}
 }
 static class PreloadOrder {
  public static IEnumerable<string> Build(bool randomFirst,IEnumerable<string> random,IEnumerable<string> pages,IEnumerable<string> back,IEnumerable<string> nearby,IEnumerable<string> jumps) {
   var order=randomFirst?random.Concat(back).Concat(pages).Concat(nearby).Concat(jumps):pages.Concat(nearby.Take(8)).Concat(back).Concat(random).Concat(jumps).Concat(nearby.Skip(8));
   return order.Distinct(PicturePath.Comparer);
  }
 }
}
