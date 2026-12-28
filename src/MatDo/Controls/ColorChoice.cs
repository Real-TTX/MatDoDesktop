using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using MatDo.Core.Models;

namespace MatDo.Controls;

/// <summary>The colour of a project or label: MatDo's palette as round buttons with the name as tooltip; the chosen one carries a check.</summary>
internal sealed class ColorChoice : WrapPanel
{
    private readonly List<(string Hex, Button Button, MatIcon Check)> _buttons = [];
    private string _selected = Palette.Colors[^2].Hex;

    public ColorChoice()
    {
        Orientation = Orientation.Horizontal;
        ItemSpacing = 6;
        LineSpacing = 6;
        foreach (var (hex, name) in Palette.Colors)
        {
            var check = new MatIcon { Icon = "check", Size = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
            check.Use(MatIcon.ForegroundProperty, "Mat.Surface");
            var button = new Button
            {
                Content = new Panel { Width = 24, Height = 24, Children = { TaskCells.Dot(hex, 24), check } },
                Padding = new Thickness(3),
            }.Themed("MatButton.Icon");
            AutomationProperties.SetName(button, NameOf(name));
            ToolTip.SetTip(button, NameOf(name));
            var chosen = hex;
            button.Click += (_, _) => Selected = chosen;
            _buttons.Add((hex, button, check));
            Children.Add(button);
        }

        Selected = _selected;
        AutomationProperties.SetName(this, T("Farbe", "Color"));
    }

    /// <summary>The name of a colour of MatDo's palette (the domain names them in German) in the language of the app.</summary>
    internal static string NameOf(string name) => name switch
    {
        "Rot" => T("Rot", "Red"),
        "Orange" => T("Orange", "Orange"),
        "Gelb" => T("Gelb", "Yellow"),
        "Hellgrün" => T("Hellgrün", "Light green"),
        "Grün" => T("Grün", "Green"),
        "Petrol" => T("Petrol", "Teal"),
        "Himmelblau" => T("Himmelblau", "Sky blue"),
        "Blau" => T("Blau", "Blue"),
        "Violett" => T("Violett", "Violet"),
        "Lila" => T("Lila", "Purple"),
        "Pink" => T("Pink", "Pink"),
        "Beere" => T("Beere", "Berry"),
        "Lachs" => T("Lachs", "Salmon"),
        "Grau" => T("Grau", "Gray"),
        "Taupe" => T("Taupe", "Taupe"),
        _ => name,
    };

    /// <summary>The colour chosen (one of the palette).</summary>
    public string Selected
    {
        get => _selected;
        set
        {
            _selected = Palette.IsColor(value) ? Palette.Colors.First(color => color.Hex.Equals(value, StringComparison.OrdinalIgnoreCase)).Hex : Palette.Colors[^2].Hex;
            foreach (var (hex, _, check) in _buttons)
            {
                check.IsVisible = hex == _selected;
            }
        }
    }
}
