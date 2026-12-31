using System.Collections.Generic;

namespace ConditioningControlPanel.Avalonia.Views.Features;

// The main rail's eight doors, one sign each. The main tubes sit on the door's own hue (NavStripTable.AccentRgb),
// so the coloured coin frame and the sign belong together.
internal sealed partial class NeonTile
{
    /// <summary>The rail section's sign key. The prefix keeps it apart from the tiles, the street and the rack.</summary>
    internal static string DoorSign(string section) => "door." + section;

    private static Design? RailDesign(string key)
    {
        string[] light;
        var parts = new List<(string, Tube[])>();
        void Part(string name, params Tube[] tubes) => parts.Add((name, tubes));
        switch (key)
        {
            case "door.home":
                light = ["#d3beff", "#a37dff", "#7d5cff"];
                Part("walls", new Tube("M27 47V82Q27 91 36 91H84Q93 91 93 82V47", 8.6f, Glass: .115f));
                Part("roof", new Tube("M12 50L54 13Q60 8 66 13L108 50", 9f));
                Part("door", new Tube("M49 90V70Q49 59 60 59Q71 59 71 70V90", 7.4f, "#ffd84a", .3f));
                break;
            case "door.studio":
                light = ["#ffb8dc", "#ff57ae", "#ff3f9c"];
                Part("tracks", new Tube("M26 8V44 M26 72V92 M60 8V16 M60 44V92 M94 8V54 M94 82V92", 8f));
                Part("faders", new Tube("M18 50H34Q39 50 39 55V61Q39 66 34 66H18Q13 66 13 61V55Q13 50 18 50Z", 7.6f, "#5ff2ff", .35f),
                    new Tube("M52 22H68Q73 22 73 27V33Q73 38 68 38H52Q47 38 47 33V27Q47 22 52 22Z", 7.6f, "#ffd84a", .35f),
                    new Tube("M86 60H102Q107 60 107 65V71Q107 76 102 76H86Q81 76 81 71V65Q81 60 86 60Z", 7.6f, "#5ff2ff", .35f));
                break;
            case "door.companion":
                light = ["#f6c6ff", "#dd62ff", "#b04cff"];
                Part("head", new Tube("M36 32H84Q102 32 102 50V73Q102 91 84 91H36Q18 91 18 73V50Q18 32 36 32Z", 8.6f, Glass: .115f));
                Part("ears", new Tube("M6 54V69 M114 54V69", 7.6f));
                Part("antenna", new Tube("M60 30V21", 7f), new Tube("M60 10h.1", 12f, "#ffd84a"));
                Part("eyes", new Tube("M42 54v4 M78 54v4", 11f, "#5ff2ff"));
                Part("smile", new Tube("M45 73Q60 83 75 73", 6.8f, "#ffd84a"));
                break;
            case "door.play":
                light = ["#c3ccff", "#6f7cff", "#5a5cff"];
                Part("pad", new Tube("M39 16H81C102 16 108 40 111 65C113 87 96 93 86 79L79 69H41L34 79C24 93 7 87 9 65C12 40 18 16 39 16Z", 8.8f, Glass: .115f));
                Part("cross", new Tube("M39 31V53 M28 42H50", 7.8f, "#5ff2ff"));
                Part("buttons", new Tube("M76 50h.1", 12f, "#ff6fc8"), new Tube("M90 36h.1", 12f, "#ffd84a"));
                break;
            case "door.social":
                light = ["#bfe4ff", "#4aa8ff", "#3d84ff"];
                Part("friend", new Tube("M112 32a23 23 0 1 1-46 0 23 23 0 1 1 46 0Z", 8f, "#ff7fd0", .115f),
                    new Tube("M81 28h.1 M97 28h.1", 7f, "#ff7fd0"), new Tube("M80 39Q89 46 98 39", 5.4f, "#ff7fd0"));
                Part("face", new Tube("M74 61a32 32 0 1 1-64 0 32 32 0 1 1 64 0Z", 8.6f, Glass: .115f),
                    new Tube("M31 54v2 M53 54v2", 8.4f, "#ffd84a"), new Tube("M28 70Q42 82 56 70", 6.8f, "#ffd84a"));
                break;
            case "door.you":
                light = ["#ffd3b4", "#ff8a4f", "#ff5f4a"];
                Part("head", new Tube("M81 30a21 21 0 1 1-42 0 21 21 0 1 1 42 0Z", 8.8f, Glass: .2f));
                Part("shoulders", new Tube("M17 92V88C17 71 32 63 60 63C88 63 103 71 103 88V92Z", 8.8f, Glass: .2f));
                break;
            case "door.library":
                light = ["#dcffc4", "#7ee07a", "#35c78c"];
                Part("books", new Tube("M18 14H34Q38 14 38 18V88Q38 92 34 92H18Q14 92 14 88V18Q14 14 18 14Z M14 34H38", 8f, Glass: .115f),
                    new Tube("M42 30H58Q62 30 62 34V88Q62 92 58 92H42", 8f, "#ffd84a", .115f));
                Part("leaning", new Tube("M72 27L86 22Q90 21 91 25L110 82Q111 86 107 87L95 91Q91 92 90 88L70 32Q69 28 72 27Z", 8f, Glass: .115f));
                break;
            case "door.settings":
                light = ["#d3beff", "#a884ff", "#8566ff"];
                Part("gear", new Tube("M52.4 16.9L53.2 4.5L66.8 4.5L67.6 16.9A34 34 0 0 1 78 21.2L87.4 13L97 22.6L88.8 32A34 34 0 0 1 93.1 42.4L105.5 43.2L105.5 56.8L93.1 57.6A34 34 0 0 1 88.8 68L97 77.4L87.4 87L78 78.8A34 34 0 0 1 67.6 83.1L66.8 95.5L53.2 95.5L52.4 83.1A34 34 0 0 1 42 78.8L32.6 87L23 77.4L31.2 68A34 34 0 0 1 26.9 57.6L14.5 56.8L14.5 43.2L26.9 42.4A34 34 0 0 1 31.2 32L23 22.6L32.6 13L42 21.2A34 34 0 0 1 52.4 16.9Z", 7.6f, Glass: .115f));
                Part("heart", new Tube("M60 65C54.5 60.5 45 54 45 45.5C45 37 55.5 35 60 43C64.5 35 75 37 75 45.5C75 54 65.5 60.5 60 65Z", 7f, "#ff6fc8", .4f));
                break;
            default: return null;
        }
        return new Design(light, parts);
    }
}
