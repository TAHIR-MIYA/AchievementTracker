using System;
using System.Collections.Generic;
using System.Drawing;

namespace AchievementTracker
{
    public sealed class PopupStylePalette
    {
        public string Id { get; }
        public string Name { get; }
        public Color Surface { get; }
        public Color Raised { get; }
        public Color Border { get; }
        public Color Accent { get; }
        public Color Text { get; }

        public PopupStylePalette(string id, string name, Color surface, Color raised, Color border, Color accent, Color text)
        {
            Id = id;
            Name = name;
            Surface = surface;
            Raised = raised;
            Border = border;
            Accent = accent;
            Text = text;
        }
    }

    public static class PopupStyles
    {
        private static readonly PopupStylePalette[] styles =
        {
            new PopupStylePalette("classic", "Classic", Theme.Surface, Theme.Raised, Theme.Border, Theme.Accent, Theme.Text),
            new PopupStylePalette("steam", "Steam", ColorTranslator.FromHtml("#171D26"), ColorTranslator.FromHtml("#1B2838"),
                ColorTranslator.FromHtml("#31506B"), ColorTranslator.FromHtml("#66C0F4"), ColorTranslator.FromHtml("#F3F4F7")),
            new PopupStylePalette("playstation", "PlayStation", ColorTranslator.FromHtml("#151A23"), ColorTranslator.FromHtml("#1D2634"),
                ColorTranslator.FromHtml("#3D6288"), ColorTranslator.FromHtml("#55A8FF"), ColorTranslator.FromHtml("#F3F6FB")),
            new PopupStylePalette("xbox", "Xbox", ColorTranslator.FromHtml("#101A12"), ColorTranslator.FromHtml("#1A2B1D"),
                ColorTranslator.FromHtml("#3D6845"), ColorTranslator.FromHtml("#80C342"), ColorTranslator.FromHtml("#F2F7F1")),
            new PopupStylePalette("minimal", "Minimal", ColorTranslator.FromHtml("#111318"), ColorTranslator.FromHtml("#111318"),
                ColorTranslator.FromHtml("#40434A"), ColorTranslator.FromHtml("#E8EBF1"), ColorTranslator.FromHtml("#E8EBF1"))
        };

        public static IReadOnlyList<PopupStylePalette> All => styles;

        public static string[] Ids
        {
            get
            {
                string[] values = new string[styles.Length];
                for (int i = 0; i < styles.Length; i++) values[i] = styles[i].Id;
                return values;
            }
        }

        public static PopupStylePalette Get(string? id)
        {
            foreach (PopupStylePalette style in styles)
                if (string.Equals(style.Id, id, StringComparison.OrdinalIgnoreCase)) return style;
            return styles[0];
        }

        public static bool IsValid(string? id)
        {
            foreach (PopupStylePalette style in styles)
                if (string.Equals(style.Id, id, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
