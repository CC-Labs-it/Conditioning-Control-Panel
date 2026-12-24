using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Features;

// The tutorial street's signs, in the same 120 x 100 box and tube style as the dashboard tiles.
// Part order is the order the tubes light up in.
internal sealed partial class NeonTile
{
    private static Design? StreetDesign(string key)
    {
        string[] light;
        var parts = new List<(string, Tube[])>();
        void Part(string name, params Tube[] tubes) => parts.Add((name, tubes));
        switch (key)
        {
            case "rate":
                light = ["#8dffe2", "#19dcc4", "#0098d0"];
                Part("clock", new Tube("M108 53a30 30 0 1 1-60 0 30 30 0 1 1 60 0Z", 8.4f, Glass: 0.115f),
                    new Tube("M78 36V54L89 62", 6.6f, "#ffd84a"));
                Part("soapLow", new Tube("M34 83a6 6 0 1 1-12 0 6 6 0 1 1 12 0Z", 6.2f, Glass: 0.115f));
                Part("soapMid", new Tube("M32 58a9 9 0 1 1-18 0 9 9 0 1 1 18 0Z", 7f, Glass: 0.115f));
                Part("soapTop", new Tube("M40 25a12 12 0 1 1-24 0 12 12 0 1 1 24 0Z", 7.6f, Glass: 0.115f),
                    new Tube("M22 23q1-3 4-4", 3.6f, "#c8fff2"));
                break;
            case "media":
                light = ["#b9c4ff", "#6484ff", "#8a55ff"];
                Part("folder", new Tube("M21 16H41Q45 16 48 20L53 27H99Q107 27 107 35V78Q107 86 99 86H21Q13 86 13 78V24Q13 16 21 16Z", 8.4f, Glass: 0.115f));
                Part("hills", new Tube("M29 71L46 51L58 64L73 47L91 71", 6.6f, "#5ff2ff"));
                Part("sun", new Tube("M42.5 42a4.5 4.5 0 1 1-9 0 4.5 4.5 0 1 1 9 0Z", 5f, "#ffd84a", Glass: 0.5f));
                break;
            case "size":
                light = ["#94f4ff", "#22b4ff", "#3b68ff"];
                Part("soapSmall", new Tube("M31 75a10 10 0 1 1-20 0 10 10 0 1 1 20 0Z", 7.2f, Glass: 0.115f));
                Part("soapBig", new Tube("M109 48a35 35 0 1 1-70 0 35 35 0 1 1 70 0Z", 8.4f, Glass: 0.115f));
                Part("arrows", new Tube("M59 63L89 33 M74 32H90V48 M58 48V64H74", 6.6f, "#ff6fc8"));
                break;
            case "save":
                light = ["#a4ffcf", "#22e2a2", "#00a5b8"];
                Part("disk", new Tube("M27 13H83L101 31V79Q101 87 93 87H27Q19 87 19 79V21Q19 13 27 13Z", 8.4f, Glass: 0.115f));
                Part("shutter", new Tube("M39 20.5V29Q39 33 43 33H70Q74 33 74 29V20.5", 6.4f, "#7fe9ff"));
                Part("star", new Tube("M60 48L64.9 57.2L75.2 59.1L68 66.6L69.4 76.9L60 72.4L50.6 76.9L52 66.6L44.8 59.1L55.1 57.2Z", 6f, "#ffd84a", Glass: 0.4f));
                break;
            case "triggers":
                light = ["#ffa6ee", "#ff3fbd", "#c43cff"];
                Part("soap", new Tube("M88 54a34 34 0 1 1-68 0 34 34 0 1 1 68 0Z", 8.4f, Glass: 0.115f),
                    new Tube("M34 47q3-10 12-13", 4.4f, "#ffc4f2"));
                Part("bolt", new Tube("M60 33L43 57H55L50 77L69 51H57Z", 6f, "#ffd84a", Glass: 0.45f));
                Part("soapTiny", new Tube("M109 21a9 9 0 1 1-18 0 9 9 0 1 1 18 0Z", 7f, Glass: 0.115f));
                break;
            case "center":
                light = ["#8feaff", "#35a4ff", "#5a68ff"];
                Part("monitor", new Tube("M20 13H100Q108 13 108 21V64Q108 72 100 72H20Q12 72 12 64V21Q12 13 20 13Z M60 73V86 M43 87H77", 8.4f, Glass: 0.115f));
                Part("picLeft", new Tube("M23 28H34V57H23Z", 6f, "#ff9a3c", Glass: 0.45f));
                Part("picRight", new Tube("M86 28H97V57H86Z", 6f, "#ff9a3c", Glass: 0.45f));
                Part("push", new Tube("M55 42.5H45 M50.5 36L44.5 42.5L50.5 49 M65 42.5H75 M69.5 36L75.5 42.5L69.5 49", 5.4f, "#ff6fc8"));
                break;
            case "second":
                light = ["#ffd08a", "#ff7f45", "#ff3f78"];
                Part("backCard", new Tube("M22 70Q15 69 15 62V20Q15 12 23 12H66Q73 12 76 17", 7.6f, "#b98bff"));
                Part("card", new Tube("M43 29H86L105 47V80Q105 88 97 88H43Q35 88 35 80V37Q35 29 43 29Z", 8.4f, Glass: 0.115f));
                Part("plus", new Tube("M69 45V74 M54.5 59.5H83.5", 7.4f, "#ffd84a"));
                break;
            case "session":
                light = ["#ffe48a", "#ffac2e", "#ff692a"];
                Part("ticket", new Tube("M18.7 30.9L93 19.1Q100.4 17.9 101.6 25.4L102.9 33.7C92 36.4 94.9 55 106.2 54.2L107.5 62.5Q108.7 69.9 101.3 71.1L27 82.9Q19.6 84.1 18.4 76.6L17.1 68.3C28 65.6 25.1 47 13.8 47.8L12.5 39.5Q11.3 32.1 18.7 30.9Z", 8.4f, Glass: 0.115f));
                Part("play", new Tube("M44.1 40.4L67.9 49.7L48.2 66Z", 6.8f, "#74ffb8", Glass: 0.4f));
                Part("stub", new Tube("M81.5 33.4L81.5 33.5 M83.7 47.2L83.7 47.3 M85.9 61.1L85.9 61.2", 6f, "#ff6fc8"));
                break;
            case "sound":
                light = ["#d3b0ff", "#8c5cff", "#5648ff"];
                Part("speaker", new Tube("M20 37H31L52 20Q57 17 57 23V77Q57 83 52 80L31 63H20Q13 63 13 56V44Q13 37 20 37Z", 8.4f, Glass: 0.115f));
                Part("waveIn", new Tube("M71 37Q80 50 71 63", 7f, "#ff6fc8"));
                Part("waveOut", new Tube("M84 29Q98 50 84 71", 7f, "#ff6fc8"));
                Part("soapTiny", new Tube("M112.5 16a7.5 7.5 0 1 1-15 0 7.5 7.5 0 1 1 15 0Z", 6.4f, "#5ff2ff", Glass: 0.115f));
                break;
            case "speed":
                light = ["#a0fbff", "#26ccff", "#2a80ff"];
                Part("soap", new Tube("M108 50a32 32 0 1 1-64 0 32 32 0 1 1 64 0Z", 8.4f, Glass: 0.115f),
                    new Tube("M58 43q3-9 11-12", 4.4f, "#d2fdff"));
                Part("lineMid", new Tube("M9 50H32", 7f, "#d777ff"));
                Part("lineTop", new Tube("M20 28H41", 6.4f, "#d777ff"));
                Part("lineLow", new Tube("M20 72H41", 6.4f, "#d777ff"));
                break;
            case "game":
                light = ["#c2ff8f", "#40e87c", "#00b494"];
                Part("pad", new Tube("M36 22H84C101 22 108 44 110 64C111 83 95 85 88 74L82 65H38L32 74C25 85 9 83 10 64C12 44 19 22 36 22Z", 8.4f, Glass: 0.115f));
                Part("cross", new Tube("M37 34V52 M28 43H46", 6.8f, "#5ff2ff"));
                Part("buttonA", new Tube("M79 49h.1", 10f, "#ff6fc8"));
                Part("buttonB", new Tube("M91 38h.1", 10f, "#ffd84a"));
                break;
            case "meet":
                light = ["#ffb9d4", "#ff5a9c", "#ff4766"];
                Part("bubble", new Tube("M27 28H69Q85 28 85 44V60Q85 76 69 76H51L33 91V76H27Q11 76 11 60V44Q11 28 27 28Z", 8.4f, Glass: 0.115f));
                Part("smile", new Tube("M36 57Q48 69 60 57", 6.4f, "#ffd84a"));
                Part("eyes", new Tube("M35 44v2 M61 44v2", 7.4f, "#ffd84a"));
                Part("heart", new Tube("M100 30.4C96.4 27.4 88 22 88 15.6C88 8.8 96 7 100 13C104 7 112 8.8 112 15.6C112 22 103.6 27.4 100 30.4Z", 6f, "#ff8fe0", Glass: 0.4f));
                break;
            case "style":
                light = ["#a8ffe0", "#22dfb0", "#00a4b4"];
                Part("maskHappy", new Tube("M10 14Q32 22 54 14C57 36 53 64 32 70C11 64 7 36 10 14Z", 7.8f, Glass: 0.115f),
                    new Tube("M20 33q4-5 8 0 M36 33q4-5 8 0 M22 47Q32 57 42 47", 5f));
                Part("maskCool", new Tube("M67 34Q89 42 111 34C114 55 110 82 89 88C68 82 64 55 67 34Z", 7.8f, "#b98bff", Glass: 0.115f),
                    new Tube("M77 54h7 M94 54h7 M81 71Q90 72 97 66", 5f, "#d9b3ff"));
                Part("swap", new Tube("M70 16H97 M90 8L98 16L90 24 M50 85H23 M30 77L22 85L30 93", 5.6f, "#ffd84a"));
                break;
            case "quests":
                light = ["#fff08c", "#ffcb2b", "#ff961c"];
                Part("board", new Tube("M45 18H33Q25 18 25 26V82Q25 90 33 90H87Q95 90 95 82V26Q95 18 87 18H75 M50 10H70Q75 10 75 15V21Q75 26 70 26H50Q45 26 45 21V15Q45 10 50 10Z", 8f, Glass: 0.115f));
                Part("tickTop", new Tube("M38 47L45 54L57 40", 6.8f, "#74ffb8"),
                    new Tube("M69 48H81", 6f, "#ffe27a"));
                Part("tickLow", new Tube("M38 70L45 77L57 63", 6.8f, "#74ffb8"),
                    new Tube("M69 71H81", 6f, "#ffe27a"));
                break;
            case "shop":
                light = ["#ffb2f0", "#ff4fc2", "#b94cff"];
                Part("bag", new Tube("M27 34H93Q98 34 99 39L104 80Q105 89 96 89H24Q15 89 16 80L21 39Q22 34 27 34Z", 8.4f, Glass: 0.115f));
                Part("handle", new Tube("M43 46V28A17 17 0 0 1 77 28V46", 7f));
                Part("star", new Tube("M60 53.5L64.1 61.3L72.8 62.8L66.7 69.2L67.9 77.9L60 74L52.1 77.9L53.3 69.2L47.2 62.8L55.9 61.3Z", 5.6f, "#ffd84a", Glass: 0.45f));
                break;
            case "another":
                light = ["#9fe6ff", "#2f9dff", "#4b5cff"];
                Part("base", new Tube("M23 62H77Q86 62 86 71V81Q86 90 77 90H23Q14 90 14 81V71Q14 62 23 62Z", 8.4f, Glass: 0.115f),
                    new Tube("M68 76h.1", 8f, "#74ffb8"));
                Part("stick", new Tube("M62 24a14 14 0 1 1-28 0 14 14 0 1 1 28 0Z", 8f, "#ff5570", Glass: 0.115f),
                    new Tube("M48 41V56", 7f, "#ff8b98"));
                Part("plus", new Tube("M97 22V48 M84 35H110", 7.4f, "#ffd84a"));
                break;
            case "ramp":
                light = ["#ffee94", "#ffba20", "#ff781c"];
                Part("hill", new Tube("M20 88H98Q106 88 106 80V48Q106 41 99 42C80 44 70 52 58 65C46 78 34 81 20 81Q12 82 12 85Q12 88 20 88Z", 8f, Glass: 0.115f));
                Part("arrow", new Tube("M16 62C38 60 48 46 58 34C67 23 76 18 90 16 M78 8L92 15.5L83 29", 7f, "#ff6fc8"));
                Part("twinkle", new Tube("M29 17Q29 27 19 27Q29 27 29 37Q29 27 39 27Q29 27 29 17Z", 4.4f, "#fff08c"));
                break;
            case "scheduler":
                light = ["#ffa694", "#ff4f60", "#ff2f88"];
                Part("clock", new Tube("M89 56a29 29 0 1 1-58 0 29 29 0 1 1 58 0Z", 8.4f, Glass: 0.115f),
                    new Tube("M36 82L30 90 M84 82L90 90", 8f));
                Part("bells", new Tube("M20 37Q14 25 24 18Q34 11 44 19Z", 7f, "#ff9a3c", Glass: 0.115f),
                    new Tube("M100 37Q106 25 96 18Q86 11 76 19Z", 7f, "#ff9a3c", Glass: 0.115f));
                Part("hands", new Tube("M60 40V57L71 63", 6.6f, "#ffd84a"));
                break;
            case "monitor":
                light = ["#aad4ff", "#4487ff", "#5c4dff"];
                Part("screenOff", new Tube("M16 40H42Q49 40 49 47V67Q49 74 42 74H16Q9 74 9 67V47Q9 40 16 40Z M29 75V87 M20 88H38", 7.4f, Glass: 0.115f));
                Part("arrow", new Tube("M30 27C42 13 60 12 72 22 M75 10L74 24L60 25", 6.6f, "#ffd84a"));
                Part("screenOn", new Tube("M75 35H105Q112 35 112 42V67Q112 74 105 74H75Q68 74 68 67V42Q68 35 75 35Z M90 75V87 M79 88H101", 8f, "#38f0ff", Glass: 0.34f));
                Part("heart", new Tube("M90 63.5C87.3 61.3 81 57.3 81 52.5C81 47.4 87 46 90 50.5C93 46 99 47.4 99 52.5C99 57.3 92.7 61.3 90 63.5Z", 5.4f, "#ff6fc8", Glass: 0.6f));
                break;
            case "froth":
                light = ["#ffc9f2", "#ff79d6", "#b86cff"];
                Part("merged", new Tube("M58 82C49 90 35 91 25 84C14 76 12 61 20 50C30 37 48 35 59 44C67 34 84 31 95 39C108 48 110 66 101 77C91 89 71 91 58 82Z", 8.4f, Glass: 0.115f),
                    new Tube("M26 60Q29 49 39 47 M88 78Q95 75 97 68", 4.6f, "#a8f3ff"));
                Part("soap", new Tube("M60 20a11 11 0 1 1-22 0 11 11 0 1 1 22 0Z", 7f, "#5ff2ff", Glass: 0.115f),
                    new Tube("M81 15a7 7 0 1 1-14 0 7 7 0 1 1 14 0Z", 6f, "#a8f3ff", Glass: 0.115f));
                Part("pull", new Tube("M48 63H70 M59 52V74", 6.6f, "#ffd84a"));
                break;
            case "create":
                light = ["#d2ff80", "#62e86c", "#06c09c"];
                Part("strip", new Tube("M55 68H21Q13 68 13 60V20Q13 12 21 12H95Q103 12 103 20V33", 8.4f));
                Part("holes", new Tube("M27 25h.1 M42.5 25h.1 M58 25h.1 M73.5 25h.1 M89 25h.1 M27 55h.1 M42.5 55h.1 M58 55h.1", 6f, "#5ff2ff"));
                Part("play", new Tube("M50 34L63 40.5L50 47Z", 5.6f, "#ff6fc8", Glass: 0.4f));
                Part("pencil", new Tube("M97 47L107 57L77 87L61 92L66 77Z", 7f, "#ffd84a", Glass: 0.3f));
                break;
            case "finale":
                light = ["#ffa0d2", "#ff3f90", "#ff3a58"];
                Part("heart", new Tube("M60 92C49 82 20 68 20 50C20 32 45 27 60 43C75 27 100 32 100 50C100 68 71 82 60 92Z", 8.4f, Glass: 0.115f));
                Part("crown", new Tube("M45 26L40 9L52 16L60 6L68 16L80 9L75 26Z", 6.4f, "#ffd84a", Glass: 0.35f));
                Part("star", new Tube("M60 52L63.3 58.5L70.5 59.6L65.3 64.7L66.5 71.9L60 68.6L53.5 71.9L54.7 64.7L49.5 59.6L56.7 58.5Z", 5.2f, "#ffc2e6", Glass: 0.4f));
                break;
            case "deck":
                light = ["#ffb0ea", "#ff4fb4", "#a44bff"];
                Part("cardBack", new Tube("M71 19L94 23Q99 24 98 29L91 75Q90 80 85 79L79 78", 7.6f, "#5ff2ff"));
                Part("cardFront", new Tube("M25 29L54 20Q59 19 61 24L74 68Q75 73 70 75L41 84Q36 85 34 80L21 36Q20 31 25 29Z", 8.4f, Glass: 0.115f));
                Part("star", new Tube("M47.5 41L51 48.2L58.8 49.2L53 54.6L54.6 62.4L47.5 58.5L40.4 62.4L42 54.6L36.2 49.2L44 48.2Z", 5.6f, "#ffd84a", Glass: 0.4f));
                break;
            case "race":
                light = ["#c8ff8a", "#4be27a", "#00b69c"];
                Part("pole", new Tube("M27 12V90", 7.4f, "#ffd84a"));
                Part("flag", new Tube("M27 17C43 9 56 26 72 18C82 13 91 14 101 18V58C91 54 82 53 72 58C56 66 43 49 27 57Z", 8.2f, Glass: 0.115f));
                Part("checks", new Tube("M50 19V55 M76 18V55 M31 37C45 30 57 46 73 38C82 33 90 34 97 37", 5.4f, "#5ff2ff"));
                break;
            case "rabbit":
                light = ["#ffc6ea", "#ff6cc4", "#c264ff"];
                Part("ears", new Tube("M43 43C35 32 32 10 42 10C52 10 54 28 53 39 M67 39C66 28 68 10 78 10C88 10 85 32 77 43", 8f, Glass: 0.115f));
                Part("face", new Tube("M91 65a31 24 0 1 1-62 0 31 24 0 1 1 62 0Z", 8.4f, Glass: 0.115f));
                Part("eyes", new Tube("M48 60v3 M72 60v3", 7.4f, "#5ff2ff"));
                Part("nose", new Tube("M54 72Q57 77 60 73Q63 77 66 72", 5.4f, "#ffd84a"));
                break;
            case "arcade":
                light = ["#c2b0ff", "#7c6bff", "#4a7dff"];
                Part("cap", new Tube("M31 50V69Q60 86 89 69V50", 8f, Glass: 0.115f));
                Part("board", new Tube("M60 17L109 38L60 59L11 38Z", 8.4f, Glass: 0.115f));
                Part("tassel", new Tube("M60 38L102 46V67", 5.8f, "#ffd84a"),
                    new Tube("M102 76v3", 9f, "#ffd84a"));
                break;
            case "look":
                light = ["#94fff0", "#22d6e8", "#2f8dff"];
                Part("soap", new Tube("M84 55a32 32 0 1 1-64 0 32 32 0 1 1 64 0Z", 8.4f, Glass: 0.115f));
                Part("heart", new Tube("M52 73C46 68 36 61 36 52C36 44 46 42 52 50C58 42 68 44 68 52C68 61 58 68 52 73Z", 6.4f, "#ff6fc8", Glass: 0.35f));
                Part("twinkle", new Tube("M97 11Q97 24 84 24Q97 24 97 37Q97 24 110 24Q97 24 97 11Z", 4.8f, "#ffe27a"),
                    new Tube("M101 70v10 M96 75h10", 4.6f, "#d777ff"));
                break;
            case "c1":
                light = ["#8ff8ff", "#27c8ff", "#1b7dff"];
                Part("monitor", new Tube("M22 12H98Q107 12 107 21V63Q107 72 98 72H22Q13 72 13 63V21Q13 12 22 12Z M60 73V86 M41 87H79", 9f, Glass: 0.115f));
                Part("smile", new Tube("M42 47Q60 65 78 47", 7.4f, "#ffd84a"));
                Part("eyes", new Tube("M43 31v3 M77 31v3", 8.6f, "#ffd84a"));
                break;
            case "c2":
                light = ["#ff9ede", "#ff3fa4", "#f0369a"];
                Part("handle", new Tube("M94 13Q100 7 106 12Q111 18 106 24L71 60L58 48Z", 8f, Glass: 0.115f));
                Part("bristles", new Tube("M50 55L64 68C62 82 46 91 24 89C33 82 31 75 34 67Q38 57 50 55Z", 7.6f, "#b98bff", Glass: 0.35f));
                Part("heart", new Tube("M32 45.1C26.9 40.9 15 33.3 15 24.2C15 14.6 26.4 12 32 20.5C37.6 12 49 14.6 49 24.2C49 33.3 37.1 40.9 32 45.1Z", 7.2f, "#ffd84a", Glass: 0.3f));
                break;
            case "c3":
                light = ["#d2b0ff", "#9a63ff", "#6a45ff"];
                Part("tracks", new Tube("M26 11V42 M26 74V89 M60 11V18 M60 50V89 M94 11V53 M94 85V89", 7.4f));
                Part("faderLeft", new Tube("M18 49H34Q39 49 39 54V62Q39 67 34 67H18Q13 67 13 62V54Q13 49 18 49Z", 7f, "#5ff2ff", Glass: 0.3f));
                Part("faderMid", new Tube("M52 25H68Q73 25 73 30V38Q73 43 68 43H52Q47 43 47 38V30Q47 25 52 25Z", 7f, "#ff6fc8", Glass: 0.3f));
                Part("faderRight", new Tube("M86 60H102Q107 60 107 65V73Q107 78 102 78H86Q81 78 81 73V65Q81 60 86 60Z", 7f, "#ffd84a", Glass: 0.3f));
                break;
            case "c4":
                light = ["#b4ffc4", "#3de88e", "#00b38a"];
                Part("hull", new Tube("M92.9 11C98.9 32.3 87.1 56.5 65.4 70.6L41.7 52.1C50.1 27.6 70.8 10.3 92.9 11Z", 8.4f, Glass: 0.115f));
                Part("fins", new Tube("M47.1 30C33.5 29 23.6 35.5 16.4 47.8L32.2 50.6 M85.6 60.1C89.8 73 85.9 84.2 75.7 94.1L69.2 79.5", 7.2f, "#5ff2ff"));
                Part("porthole", new Tube("M80.1 42.7C72 53 57.2 41.5 65.3 31.1C73.4 20.7 88.2 32.3 80.1 42.7Z", 6.4f, "#ff6fc8", Glass: 0.35f));
                Part("flame", new Tube("M39 67.8C28.9 73.1 31.4 82.1 29.9 91.7C38.8 87.9 48.2 88.1 50.8 77.1Q47.2 69.5 39 67.8Z", 7f, "#ffd84a", Glass: 0.4f));
                break;
            case "c5":
                light = ["#fff09a", "#ffc42a", "#ff8a1c"];
                Part("star", new Tube("M60 7L70.6 25.4L91.4 29.8L77.1 45.6L79.4 66.7L60 58L40.6 66.7L42.9 45.6L28.6 29.8L49.4 25.4Z", 9f, Glass: 0.115f));
                Part("ribbonLeft", new Tube("M37 74L28 91L41 88L49 94L53 79", 6.8f, "#ff6fc8", Glass: 0.2f));
                Part("ribbonRight", new Tube("M83 74L92 91L79 88L71 94L67 79", 6.8f, "#ff6fc8", Glass: 0.2f));
                Part("tick", new Tube("M51 42L58 49L70 35", 6.6f, "#74ffb8"));
                break;
            case "trophy":
                light = ["#fff2a0", "#ffc62c", "#ff8a1e"];
                Part("cup", new Tube("M35 11H85Q89 11 89 15V32C89 52 76 63 60 63C44 63 31 52 31 32V15Q31 11 35 11Z M60 64V77", 8.4f, Glass: 0.115f),
                    new Tube("M42 89H78Q78 78 67 78H53Q42 78 42 89Z", 7.6f, Glass: 0.2f));
                Part("handles", new Tube("M22 20H17C8 20 10 45 28 48 M98 20H103C112 20 110 45 92 48", 7f, "#ff9a3c"));
                Part("star", new Tube("M60 21L64.3 29L73.3 30.7L67 37.3L68.2 46.3L60 42.4L51.8 46.3L53 37.3L46.7 30.7L55.7 29Z", 6f, "#ff6fc8", Glass: 0.4f));
                break;
            default: return null;
        }
        return new Design(light, parts);
    }

    /// <summary>How a lit part sways: X, Y, turn, swell, speed, phase and the point the part turns around.</summary>
    internal readonly record struct Sway(double X, double Y, double Turn, double Swell, double Hz, double Phase, double Ox, double Oy);

    private static readonly Dictionary<string, Sway> Sways = new()
    {
        ["pop.soapBig"] = new(0, 1.6, 0, 0.03, 0.45, 0, 43, 58),
        ["pop.soapTop"] = new(0.8, -2.2, 0, 0, 0.6, 1, 60, 50),
        ["pop.soapTiny"] = new(-1, 2, 0, 0, 0.8, 2, 60, 50),
        ["pop.twinkle"] = new(0, 0, 10, 0.16, 0.9, 0, 34, 17),
        ["rate.clock"] = new(0, 0, 3, 0, 0.7, 0, 78, 53),
        ["rate.soapLow"] = new(0, 3, 0, 0, 0.9, 0, 60, 50),
        ["rate.soapMid"] = new(1, 3, 0, 0, 0.8, 1, 60, 50),
        ["rate.soapTop"] = new(-1, 2.6, 0, 0, 0.7, 2, 60, 50),
        ["media.folder"] = new(0, 1, 0, 0, 0.45, 0, 60, 50),
        ["media.hills"] = new(0, 1.6, 0, 0, 0.6, 1, 60, 50),
        ["media.sun"] = new(0, -2, 0, 0.1, 0.7, 2, 38, 42),
        ["flash.backPhoto"] = new(0, 0, -2, 0, 0.6, 0, 40, 70),
        ["flash.photo"] = new(0, 1, 1.8, 0, 0.6, 1, 60, 50),
        ["flash.rays"] = new(0, 0, 0, 0.06, 1, 0, 80, 35),
        ["size.soapSmall"] = new(0, 0, 0, -0.12, 0.6, 0, 21, 75),
        ["size.soapBig"] = new(0, 0, 0, 0.045, 0.6, 0, 74, 48),
        ["size.arrows"] = new(0, 0, 0, 0.12, 0.6, 0, 74, 48),
        ["save.disk"] = new(0, 1, 0, 0, 0.45, 0, 60, 50),
        ["save.shutter"] = new(2, 0, 0, 0, 0.7, 0, 60, 50),
        ["save.star"] = new(0, 0, 9, 0.08, 0.7, 1, 60, 64),
        ["triggers.soap"] = new(0, 1, 0, 0.03, 0.45, 0, 54, 54),
        ["triggers.bolt"] = new(0, 0, 6, 0.06, 1.1, 0, 56, 55),
        ["triggers.soapTiny"] = new(1, -2.4, 0, 0, 0.7, 1, 60, 50),
        ["center.monitor"] = new(0, 0.8, 0, 0, 0.4, 0, 60, 50),
        ["center.picLeft"] = new(-1.6, 0, 0, 0, 0.7, 0, 60, 50),
        ["center.picRight"] = new(1.6, 0, 0, 0, 0.7, 0, 60, 50),
        ["center.push"] = new(0, 0, 0, 0.14, 0.7, 0, 60, 42.5),
        ["bounce.corners"] = new(0, 0, 0, 0.02, 0.5, 0, 60, 50),
        ["bounce.badge"] = new(5, 3, 2, 0, 0.7, 0, 60, 50),
        ["sub.speech"] = new(0, 1.2, 0, 0, 0.5, 0, 60, 50),
        ["sub.quote1"] = new(0, -2.4, 0, 0, 0.8, 0, 60, 50),
        ["sub.quote2"] = new(0, -2.4, 0, 0, 0.8, 1.2, 60, 50),
        ["sub.rays"] = new(-2.4, 0, 0, 0, 0.9, 0, 60, 50),
        ["pink.monitor"] = new(0, 0.8, 0, 0, 0.4, 0, 60, 50),
        ["pink.heart"] = new(0, 0, 0, 0.1, 0.9, 0, 60, 42),
        ["pink.shine"] = new(2, 0, 0, 0, 0.6, 0, 60, 50),
        ["second.backCard"] = new(-1.8, -1.2, 0, 0, 0.5, 0, 60, 50),
        ["second.card"] = new(1, 1, 0, 0, 0.5, 0, 60, 50),
        ["second.plus"] = new(0, 0, 6, 0.12, 0.8, 0, 69, 59.5),
        ["spiral.coil"] = new(0, 0, 9, 0, 0.25, 0, 60, 51),
        ["spiral.twinkle"] = new(0, 0, 0, 0.05, 0.8, 0, 60, 50),
        ["wipe.windshield"] = new(0, 0.6, 0, 0, 0.4, 0, 60, 50),
        ["wipe.gleam"] = new(2, 0, 0, 0, 0.5, 0, 60, 50),
        ["wipe.leftArm"] = new(0, 0, 11, 0, 0.6, 0, 49, 85),
        ["wipe.rightArm"] = new(0, 0, 11, 0, 0.6, 0, 91, 85),
        ["drain.brain"] = new(0, 0, 0, 0.03, 0.6, 0, 60, 45),
        ["drain.drop"] = new(0, 4, 0, 0, 0.8, 0, 60, 50),
        ["session.ticket"] = new(0, 0, 2.4, 0, 0.5, 0, 60, 50),
        ["session.play"] = new(0, 0, 0, 0.12, 0.8, 0, 54, 52),
        ["session.stub"] = new(0, 0, 2.4, 0, 0.5, 0, 60, 50),
        ["sound.speaker"] = new(0, 0, 0, 0.035, 1, 0, 35, 50),
        ["sound.waveIn"] = new(2, 0, 0, 0.05, 1, -0.6, 60, 50),
        ["sound.waveOut"] = new(3, 0, 0, 0.05, 1, -1.2, 60, 50),
        ["sound.soapTiny"] = new(1.5, -3, 0, 0, 0.8, 0, 60, 50),
        ["speed.soap"] = new(4, 0, 0, 0.02, 1, 0, 76, 50),
        ["speed.lineMid"] = new(-4, 0, 0, 0, 1.1, 0, 60, 50),
        ["speed.lineTop"] = new(-4, 0, 0, 0, 1.1, 1, 60, 50),
        ["speed.lineLow"] = new(-4, 0, 0, 0, 1.1, 2, 60, 50),
        ["game.pad"] = new(0, 0, 3, 0, 0.6, 0, 60, 55),
        ["game.cross"] = new(0, 1, 3, 0, 0.6, 0, 60, 55),
        ["game.buttonA"] = new(0, 1.8, 0, 0, 1.2, 0, 60, 50),
        ["game.buttonB"] = new(0, 1.8, 0, 0, 1.2, 3.1, 60, 50),
        ["meet.bubble"] = new(0, 1, 1.6, 0, 0.5, 0, 48, 80),
        ["meet.smile"] = new(0, 1.4, 0, 0, 0.5, 0, 60, 50),
        ["meet.eyes"] = new(0, 1.4, 0, 0, 0.5, 0, 60, 50),
        ["meet.heart"] = new(0, 0, 0, 0.14, 1, 0, 100, 19),
        ["style.maskHappy"] = new(0, 0, 4, 0, 0.6, 0, 34, 42),
        ["style.maskCool"] = new(0, 0, -4, 0, 0.6, 0, 87, 61),
        ["style.swap"] = new(0, 0, 0, 0.03, 0.8, 0, 60, 50),
        ["quests.board"] = new(0, 0, 1.6, 0, 0.5, 0, 60, 14),
        ["quests.tickTop"] = new(1, 0, 0, 0.05, 0.8, 0, 48, 47),
        ["quests.tickLow"] = new(1, 0, 0, 0.05, 0.8, 1.4, 48, 70),
        ["shop.bag"] = new(0, 0, 1.8, 0, 0.6, 0, 60, 20),
        ["shop.handle"] = new(0, 0, 1.8, 0, 0.6, 0, 60, 20),
        ["shop.star"] = new(0, 0, 12, 0.1, 0.8, 0, 60, 67),
        ["another.base"] = new(0, 0.6, 0, 0, 0.5, 0, 60, 50),
        ["another.stick"] = new(0, 0, 11, 0, 0.7, 0, 48, 62),
        ["another.plus"] = new(0, 0, 8, 0.13, 0.8, 0, 97, 35),
        ["ramp.hill"] = new(0, 0.8, 0, 0, 0.4, 0, 60, 50),
        ["ramp.arrow"] = new(2.4, -2.4, 0, 0, 0.7, 0, 60, 50),
        ["ramp.twinkle"] = new(0, 0, 10, 0.16, 0.9, 0, 29, 27),
        ["scheduler.clock"] = new(0, 0, 2.4, 0, 1.2, 0, 60, 50),
        ["scheduler.bells"] = new(0, -1, -3, 0, 1.4, 0, 60, 50),
        ["scheduler.hands"] = new(0, 0, 10, 0, 0.5, 0, 60, 57),
        ["monitor.screenOff"] = new(0, 0.6, 0, 0, 0.4, 0, 60, 50),
        ["monitor.arrow"] = new(2, 0, 3, 0, 0.8, 0, 52, 40),
        ["monitor.screenOn"] = new(0, 0, 0, 0.03, 0.8, 0, 90, 60),
        ["monitor.heart"] = new(0, 0, 0, 0.14, 0.9, 0, 90, 55),
        ["froth.merged"] = new(0, 0, 0, 0.05, 0.6, 0, 60, 62),
        ["froth.soap"] = new(1.2, 3.4, 0, 0, 0.7, 0, 60, 50),
        ["froth.pull"] = new(0, 0, 0, 0.16, 0.9, 0, 59, 63),
        ["create.strip"] = new(0, 0.8, 0, 0, 0.4, 0, 60, 50),
        ["create.holes"] = new(2.4, 0, 0, 0, 0.7, 0, 60, 50),
        ["create.play"] = new(0, 0, 0, 0.12, 0.8, 0, 55, 40.5),
        ["create.pencil"] = new(3, -1.5, 5, 0, 1, 0, 61, 92),
        ["finale.heart"] = new(0, 0, 0, 0.045, 0.9, 0, 60, 62),
        ["finale.crown"] = new(0, -2.4, 4, 0, 0.7, 0, 60, 26),
        ["finale.star"] = new(0, 0, 12, 0.1, 0.8, 1, 60, 63),
        ["deck.cardBack"] = new(0, 0, 4, 0, 0.6, 0, 80, 84),
        ["deck.cardFront"] = new(0, 0, -3, 0, 0.6, 0, 52, 88),
        ["deck.star"] = new(0, 0, 10, 0.1, 0.8, 0, 47.5, 53),
        ["race.pole"] = new(0, 0.4, 0, 0, 0.5, 0, 60, 50),
        ["race.flag"] = new(0, 0, 2.4, 0, 0.8, 0, 27, 50),
        ["race.checks"] = new(1, 0, 2.4, 0, 0.8, 0, 27, 50),
        ["rabbit.ears"] = new(0, -1.2, 2, 0, 0.8, 0, 60, 46),
        ["rabbit.face"] = new(0, 0.8, 0, 0, 0.5, 0, 60, 50),
        ["rabbit.eyes"] = new(0, 1, 0, 0, 0.5, 0, 60, 50),
        ["rabbit.nose"] = new(0, 1.6, 0, 0, 1.1, 0, 60, 50),
        ["arcade.cap"] = new(0, 0.8, 0, 0, 0.5, 0, 60, 50),
        ["arcade.board"] = new(0, -1, 2, 0, 0.6, 0, 60, 40),
        ["arcade.tassel"] = new(0, 0, 4, 0, 0.8, 0, 60, 38),
        ["look.soap"] = new(0, 1, 0, 0.03, 0.5, 0, 52, 55),
        ["look.heart"] = new(0, 0, 0, 0.12, 0.9, 0, 52, 57),
        ["look.twinkle"] = new(0, 0, 9, 0.14, 0.9, 0, 97, 24),
        ["c1.monitor"] = new(0, 1, 0, 0, 0.45, 0, 60, 50),
        ["c1.smile"] = new(0, 1.6, 0, 0, 0.5, 0, 60, 50),
        ["c1.eyes"] = new(0, 1.6, 0, 0, 0.5, 0, 60, 50),
        ["c2.handle"] = new(0, 0, 4, 0, 0.6, 0, 40, 80),
        ["c2.bristles"] = new(0, 0, 4, 0, 0.6, 0, 40, 80),
        ["c2.heart"] = new(0, 0, 0, 0.12, 0.9, 0, 32, 29),
        ["c3.tracks"] = new(0, 0, 0, 0, 0.5, 0, 60, 50),
        ["c3.faderLeft"] = new(0, 4, 0, 0, 0.5, 0, 60, 50),
        ["c3.faderMid"] = new(0, -4, 0, 0, 0.6, 1, 60, 50),
        ["c3.faderRight"] = new(0, 4, 0, 0, 0.7, 2, 60, 50),
        ["c4.hull"] = new(2, -2, 0, 0, 0.7, 0, 60, 50),
        ["c4.fins"] = new(2, -2, 0, 0, 0.7, 0, 60, 50),
        ["c4.porthole"] = new(2, -2, 0, 0, 0.7, 0, 60, 50),
        ["c4.flame"] = new(0, 0, 0, 0.16, 1.6, 0, 42, 70),
        ["c5.star"] = new(0, 0, 5, 0, 0.5, 0, 60, 42),
        ["c5.ribbonLeft"] = new(0, 0, 4, 0, 0.7, 0, 48, 68),
        ["c5.ribbonRight"] = new(0, 0, -4, 0, 0.7, 0, 72, 68),
        ["c5.tick"] = new(0, 0, 5, 0.12, 0.8, 0, 60, 42),
        ["trophy.cup"] = new(0, 1, 0, 0, 0.45, 0, 60, 50),
        ["trophy.handles"] = new(0, 1, 0, 0, 0.45, 0, 60, 50),
        ["trophy.star"] = new(0, 0, 12, 0.1, 0.7, 0, 60, 35),
    };

    /// <summary>A street sign: the dead glass, and each part lit, baked once.</summary>
    internal sealed record StreetSign(Bitmap Dark, IReadOnlyList<(Bitmap Image, Sway Sway)> Parts, Color[] Light);
    private static readonly Dictionary<string, StreetSign> StreetSigns = new();

    internal static StreetSign Street(string key)
    {
        if (StreetSigns.TryGetValue(key, out var cached)) return cached;
        var design = DashboardDesign(key) ?? StreetDesign(key) ?? throw new ArgumentException($"No sign for {key}", nameof(key));
        var parts = new List<(Bitmap, Sway)>();
        foreach (var (name, tubes) in design.Parts)
            parts.Add((Paint(design.Light, tubes, 3), Sways.GetValueOrDefault($"{key}.{name}")));
        return StreetSigns[key] = new(PaintDead(design), parts, Array.ConvertAll(design.Light, Color.Parse));
    }

    /// <summary>The whole street is large in memory. After the map only what is still on screen is painted again.</summary>
    internal static void ForgetStreet() => StreetSigns.Clear();

    internal static bool HasStreet(string key) => (DashboardDesign(key) ?? StreetDesign(key)) != null;

    private static Bitmap PaintDead(Design design)
    {
        using var bitmap = new SKBitmap(420, 360, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(3);
        canvas.Translate(10, 10);
        using var ink = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        foreach (var (_, tubes) in design.Parts)
        foreach (var tube in tubes)
        {
            using var path = SKPath.ParseSvgPathData(tube.Path);
            foreach (var (color, width) in new[] { (0xFF17132Au, tube.Width + 2.4f), (0xFF4B4468u, tube.Width), (0xFF7D7599u, tube.Width * .22f) })
            {
                ink.Color = new SKColor(color);
                ink.StrokeWidth = width;
                canvas.DrawPath(path, ink);
            }
        }
        return Freeze(bitmap);
    }

    /// <summary>Draws a sign centred on a point. <paramref name="size"/> is its width; <paramref name="lit"/> fills the
    /// parts one after another; <paramref name="sway"/> is how much the lit parts move.</summary>
    internal static void DrawStreet(DrawingContext dc, string key, double cx, double cy, double size, double lit,
        double time = 0, double sway = 0, double opacity = 1)
    {
        var sign = Street(key);
        double k = size / 120;
        using var fit = dc.PushTransform(Matrix.CreateTranslation(-60, -50) * Matrix.CreateScale(k, k) * Matrix.CreateTranslation(cx, cy));
        var box = new Rect(-10, -10, 140, 120);
        if (lit < 1) using (dc.PushOpacity(opacity)) dc.DrawImage(sign.Dark, box);
        for (int i = 0; i < sign.Parts.Count; i++)
        {
            double on = Math.Clamp(lit * sign.Parts.Count - i, 0, 1);
            if (on <= 0) break;
            var (image, m) = sign.Parts[i];
            using var fade = dc.PushOpacity(opacity * on);
            if (sway < .005) { dc.DrawImage(image, box); continue; }
            double w = Math.Sin(time * m.Hz * Math.Tau + m.Phase) * sway, z = 1 + m.Swell * w;
            using var move = dc.PushTransform(Matrix.CreateTranslation(-m.Ox, -m.Oy) * Matrix.CreateScale(z, z)
                * Matrix.CreateRotation(m.Turn * w * Math.PI / 180) * Matrix.CreateTranslation(m.Ox + m.X * w, m.Oy + m.Y * w));
            dc.DrawImage(image, box);
        }
    }
}
