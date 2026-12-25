using System.Collections.Generic;
namespace ChefBot
{
    // Nothing is cooking unattended while recipes are only being planned.
    public partial class ChefBotSystem
    {
        void AheadLeaves(Dictionary<int, Opt> awaited) { }
        bool AheadCooking(Appl a) => false;
    }
}
