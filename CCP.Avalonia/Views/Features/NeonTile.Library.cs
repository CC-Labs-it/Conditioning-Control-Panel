using System.Collections.Generic;

namespace ConditioningControlPanel.Avalonia.Views.Features;

// The two sources of Library > Assets no other place has a sign for. Your own folder wears the street's "media" sign.
internal sealed partial class NeonTile
{
    private static Design? LibraryDesign(string key)
    {
        string[] light;
        var parts = new List<(string, Tube[])>();
        void Part(string name, params Tube[] tubes) => parts.Add((name, tubes));
        switch (key)
        {
            // A phone that streams pictures.
            case "feed":
                light = ["#ffd9a8", "#ff8a3d", "#ff4f7a"];
                Part("phone", new Tube("M42 8H78Q88 8 88 18V84Q88 94 78 94H42Q32 94 32 84V18Q32 8 42 8Z", 8.4f, Glass: .115f));
                Part("play", new Tube("M52 34L72 47L52 60Z", 7f, "#5ff2ff", .4f));
                Part("line", new Tube("M50 77H70", 7f, "#ffd84a"));
                Part("waves", new Tube("M19 33Q9 51 19 69 M101 33Q111 51 101 69", 7f, "#ff6fc8"));
                break;
            // Two pictures, one over the other, and a plus.
            case "mixed":
                light = ["#ffc4ee", "#ff5cc4", "#a45bff"];
                Part("back", new Tube("M46 30V19Q46 10 55 10H100Q109 10 109 19V56Q109 65 100 65H88", 8f, "#5ff2ff"));
                Part("front", new Tube("M20 34H68Q77 34 77 43V82Q77 91 68 91H20Q11 91 11 82V43Q11 34 20 34Z", 8.4f, Glass: .115f));
                Part("plus", new Tube("M44 49V76 M30.500 62.500H57.500", 7.4f, "#ffd84a"));
                break;
            default: return null;
        }
        return new Design(light, parts);
    }
}
