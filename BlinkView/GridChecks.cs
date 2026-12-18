using System;
using System.Linq;
namespace BlinkView {
    static class GridChecks {
        static void Check(bool yes,string message) { if(!yes) throw new Exception("Grid: "+message); }
        public static void Run() {
            Check(GridPlan.PreviewEdge(640)==640&&GridPlan.PreviewEdge(768)==GridPlan.PreviewEdge(896),"share grid levels");
            for(int i=1;i<=8192;i++)Check(GridPlan.PreviewEdge(i)>=i&&GridPlan.PreviewEdge(i)>=GridPlan.PreviewEdge(i-1),"grid levels cover cell");
            Check(GridPlan.Page(22,100,3,1)==31,"9-grid whole next page retains selected slot");
            Check(GridPlan.Page(31,100,3,-1)==22,"previous page");
            Check(GridPlan.Page(15,17,4,1)==16 && GridPlan.Page(16,17,4,1)==16,"partial last page and boundary");
            Check(GridPlan.Page(0,17,4,-1)==0,"first page boundary");
            Check(GridPlan.Select(2,100,3,1,0)==2 && GridPlan.Select(3,100,3,-1,0)==3,"no horizontal wrap");
            Check(GridPlan.Select(8,100,3,0,1)==8 && GridPlan.Select(0,100,3,0,-1)==0,"stay inside page");
            Check(GridPlan.Select(16,17,4,1,0)==16,"empty cells cannot be selected");
            var list=Enumerable.Range(0,100).Select(n=>"photo"+n).ToArray();
            Check(GridPlan.Restore(list,"photo22","photo18",22)==22,"single navigation returns to saved selection and page");
            Check(GridPlan.Restore(list.Where(p=>p!="photo22").ToArray(),"photo22","photo18",22)==18,"deleted selection restores page anchor");
            Check(GridPlan.Restore(new string[0],"photo22","photo18",22)==-1,"empty catalog return");
            int side=1;foreach(int expected in new[]{2,3,4,1}) { side=GridPlan.Cycle(side,false);Check(side==expected,"forward cycle"); }
            foreach(int expected in new[]{4,3,2,1}) { side=GridPlan.Cycle(side,true);Check(side==expected,"reverse cycle"); }
            foreach(int count in new[]{0,1,3,4,8,9,15,16,17,103}) for(int size=1;size<=4;size++) {
                for(int i=0;i<count;i++) {
                    int start=GridPlan.Start(i,size);Check(start<=i && i<start+size*size,"selection contained");
                    var plan=GridPlan.Nearby(i,count,size,1).ToArray();
                    Check(plan.All(n=>n>=0 && n<count && n!=i) && plan.Distinct().Count()==plan.Length,"bounded unique preload plan");
                    var visible=Enumerable.Range(start,Math.Min(size*size,count-start)).Where(n=>n!=i).ToArray();
                    Check(plan.Take(visible.Length).SequenceEqual(visible),"visible images before adjacent pages");
                    Check(GridPlan.Move(i,count,size,1,0)==Math.Min(count-1,i+1),"right");
                    Check(GridPlan.Move(i,count,size,0,-1)==Math.Max(0,i-size),"up");
                }
            }
            Check(GridPlan.Move(0,0,4,1,0)==-1,"empty list");
            Check(GridPlan.Move(15,17,4,1,0)==16 && GridPlan.Start(16,4)==16,"cross page");
        }
    }
}
