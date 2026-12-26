namespace ChefBot
{
    // learning = false: the bots play with what they already know. No result changes a model, nothing new is tried for
    // practice and nothing is written to disk. What went wrong a moment ago is still remembered until the game closes,
    // so a bot does not repeat a step that keeps failing.
    internal static class LearningSwitch { internal static bool On = true; }
}
