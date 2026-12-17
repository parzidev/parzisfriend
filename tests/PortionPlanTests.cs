using System;
using ChefBot;

internal static class PortionPlanTests
{
    static int checks;
    static void Check(string name, bool value)
    {
        if (!value) throw new Exception(name);
        checks++;
    }
    static void Reject(string name, Action action)
    {
        try { action(); } catch (ArgumentOutOfRangeException) { checks++; return; }
        throw new Exception(name);
    }
    static void Main()
    {
        var coffee = new PortionPlan<int>();
        coffee.Demand(-1293050650);
        coffee.Demand(-1388933833, 3);
        coffee.Supply(-1388933833, 2);
        Check("coffee variants remain distinct", coffee.Missing(-1293050650) == 1 && coffee.Missing(-1388933833) == 1);
        Check("demand survives stock", coffee.Needed(-1388933833) == 3);
        Check("independent variant batches", coffee.BatchesNeeded(4) == 2);
        var three = new PortionPlan<string>();
        three.Demand("a", 2); three.Demand("b", 1); three.Demand("c", 7);
        Check("arbitrary three variant demand", three.BatchesNeeded(3) == 5);
        three.Supply("c", 4);
        Check("partial stock", three.Missing("c") == 3 && three.Batches("c", 2) == 2);
        three.Supply("a", 100); three.Supply("b"); three.Supply("c", 3);
        Check("stock coverage", three.Covered && three.BatchesNeeded(2) == 0);
        three.Demand("c", 2);
        Check("new orders replan", !three.Covered && three.Missing("c") == 2);
        Check("unknown variant", three.Needed("other") == 0 && three.Missing("other") == 0);
        var empty = new PortionPlan<string>();
        Check("empty covered", empty.Covered && empty.BatchesNeeded(1) == 0);
        empty.Supply("stock", 3);
        empty.Demand("stock", 4);
        Check("stock before demand", empty.Missing("stock") == 1);
        var large = new PortionPlan<int>();
        large.Demand(1, int.MaxValue); large.Demand(1);
        large.Demand(2, int.MaxValue);
        Check("demand saturation", large.Needed(1) == int.MaxValue);
        Check("batch total saturation", large.BatchesNeeded(1) == int.MaxValue);
        Check("ceiling without overflow", PortionPlan<int>.BatchCount(int.MaxValue, 0, 2) == 1073741824);
        Check("stock exceeds demand", PortionPlan<int>.BatchCount(1, int.MaxValue, 3) == 0);
        Reject("zero capacity", () => large.Batches(1, 0));
        Reject("negative capacity", () => empty.BatchesNeeded(-1));
        Reject("negative demand", () => empty.Demand("a", -1));
        Reject("negative supply", () => empty.Supply("a", -1));
        Reject("negative static demand", () => PortionPlan<int>.BatchCount(-1, 0, 1));
        Reject("negative static stock", () => PortionPlan<int>.BatchCount(0, -1, 1));
        Console.WriteLine("Passed {0} portion plan checks.", checks);
    }
}
