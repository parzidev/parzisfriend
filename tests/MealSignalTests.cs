using System;
namespace ChefBot
{
    class MealSignalTests
    {
        static int count;
        static void Check(bool ok) { if (!ok) throw new Exception("signal check " + count); count++; }
        static void Main()
        {
            var hold = new MealSignal(MealSignal.Phase.Hold,1,2,0,5);
            Check(hold.Live(5.1f) && !hold.Live(8f) && !default(MealSignal).Live(1));
            Check(hold.Kitchen(true)=="1/2 tabak hazır" && hold.Waiter(true).Contains("bekliyorum"));
            var send = new MealSignal(MealSignal.Phase.Send,2,2,0,5);
            Check(send.Kitchen(false)=="2/2 plates ready" && !send.Waiter(false).Contains("served"));
            var partial = new MealSignal(MealSignal.Phase.Send,2,2,1,5);
            Check(partial.Waiter(true)=="1/2 teslim edildi");
            var clear = new MealSignal(MealSignal.Phase.Clear,0,2,1,5);
            Check(clear.Kitchen(true)=="Masada yer yok" && clear.Waiter(true).Contains("kirli"));
            Check(!new MealSignal(MealSignal.Phase.Send,1,1,0,5).Live(5));
            Check(new MealSignal(MealSignal.Phase.Delivered,3,3,3,5).Waiter(false)=="All served");
            Console.WriteLine("PASS: "+count+" signal checks");
        }
    }
}
