using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kitchen;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly DeliveryPolicy deliveryPolicy = new DeliveryPolicy();
        readonly Dictionary<int, Vector2Int> deliveryEdges = new Dictionary<int, Vector2Int>();
        readonly Dictionary<int, Entity> deliveryTargets = new Dictionary<int, Entity>();
        bool deliveryLoaded;
        float deliverySkipLogAt = float.NegativeInfinity;
        void NoteDeliverySkip(string reason)
        {
            float clock = UnityEngine.Time.unscaledTime;
            if (clock - deliverySkipLogAt < 3f) return;
            deliverySkipLogAt = clock;
            Log("delivery deferred reason=" + reason);
        }
        string DeliveryFile => Path.Combine(TrainingRoot, "delivery-edges-v1.bin");
        string DeliveryKey(Appl table, Vector2Int edge) => RouteLayout() + "|" + Nav.Cell(table.Pos).x + "," + Nav.Cell(table.Pos).y + "|" + edge.x + "," + edge.y;

        bool DeliveryDayActive => enabled && historyDay && !Time.IsPaused && HasSingleton<SIsDayTime>()
            && !HasSingleton<SGameOver>() && !HasSingleton<CPopupEndDayData>() && !HasSingleton<SIsNightTime>();

        IEnumerable<int> ApproachMealTable(Appl table, Order order)
        {
            R = false;
            if (!deliveryLoaded)
            {
                deliveryLoaded = true;
                try { deliveryPolicy.Load(DeliveryFile); } catch (Exception e) { Log("delivery load " + e.Message); }
            }
            var originalMeal = MyHeld();
            var tried = new HashSet<Vector2Int>();
            for (int attempt = 0; attempt < 8; attempt++)
            {
                if (!DeliveryDayActive || originalMeal == Entity.Null || MyHeld() != originalMeal
                    || !MealStillOpen(order) || !MealMatches(order, originalMeal))
                {
                    NoteDeliverySkip(!DeliveryDayActive ? "inactive-day" : MyHeld() != originalMeal
                        ? "held-meal-changed" : "order-changed");
                    R = false; yield break;
                }
                var busy = MovementTraffic();
                var cells = new HashSet<Vector2Int>(nav.StandingCells(table.Pos));
                cells.UnionWith(TableFlanks(table.E, table.Pos).Select(f => f.cell));
                cells.ExceptWith(busy); cells.ExceptWith(occupiedSeats); cells.ExceptWith(tried);
                cells.ExceptWith(deliveryEdges.Where(p => p.Key != cur.Index).Select(p => p.Value));
                // Never reserve a route through a guest; the normal Go checks remain active.
                var options = cells.Select(c => new { Cell = c, Path = nav.ServicePath(MyPos,
                    new HashSet<Vector2Int> { c }, ServerWashNavigation, busy) }).Where(x => x.Path != null)
                    .OrderBy(x => deliveryPolicy.Cost(DeliveryKey(table, x.Cell), x.Path.Count)).ToList();
                if (options.Count == 0) { R = false; yield break; }
                var chosen = options[0];
                deliveryEdges[cur.Index] = chosen.Cell;
                deliveryTargets[cur.Index] = table.E;
                Log("delivery edge target=" + table.E.Index + " cell=" + chosen.Cell + " alternatives=" + options.Count);
                float started = Now; int day = routeDay, pause = routePause;
                bool arrived = false;
                try
                {
                    foreach (var step in Go(table.E, timeout: 5f)) yield return step;
                    arrived = R;
                }
                finally
                {
                    if (!arrived)
                    {
                        deliveryEdges.Remove(cur.Index);
                        deliveryTargets.Remove(cur.Index);
                        if (day == routeDay && pause == routePause && DeliveryDayActive
                            && MyHeld() == originalMeal && MealStillOpen(order)
                            && DeliveryPolicy.ValidTrial(true, true, false, Now - started))
                            ObserveDelivery(table, chosen.Cell, Now - started, false);
                    }
                }
                if (arrived) { R = true; yield break; }
                tried.Add(chosen.Cell);
            }
            R = false;
        }
        void ObserveDelivery(Appl table, Vector2Int edge, float seconds, bool delivered)
        {
            if (!LearningSwitch.On) return;
            deliveryPolicy.Observe(DeliveryKey(table, edge), seconds, delivered);
            Log("delivery learned cell=" + edge + " delivered=" + delivered + " seconds=" + seconds.ToString("F1"));
            try { deliveryPolicy.Save(DeliveryFile); } catch (Exception e) { Log("delivery save " + e.Message); }
        }
    }
}
