using Microsoft.Maui.Controls.Shapes;

namespace TurfTime2.Helpers;

/// <summary>Small code-built controls shared by the Chat poll card, poll results and poll creation pages.</summary>
public static class PollUi
{
    public static PitchVolt.Pair AnswerColor(string answer) => answer switch
    {
        "yes" => PitchVolt.Primary,
        "no" => PitchVolt.Danger,
        "maybe" => PitchVolt.Warning,
        _ => PitchVolt.Outline
    };

    public static Button AnswerButton(string answer, bool selected, bool enabled, Func<Task> onTap, string? text = null)
    {
        var b = new Button
        {
            Text = text ?? PollLogic.AnswerLabel(answer),
            FontSize = 13,
            FontFamily = "InterSemiBold",
            CornerRadius = 16,
            Padding = new Thickness(12, 2),
            MinimumHeightRequest = 34,
            HeightRequest = 34,
            MinimumWidthRequest = 56,
            BorderWidth = 1,
            IsEnabled = enabled,
            Opacity = enabled ? 1 : 0.55,
        };
        if (selected)
        {
            b.SetPv(VisualElement.BackgroundColorProperty, AnswerColor(answer));
            b.SetPv(Button.BorderColorProperty, AnswerColor(answer));
            b.SetPv(Button.TextColorProperty, answer == "maybe" ? PitchVolt.OnVolt : PitchVolt.OnPrimary);
        }
        else
        {
            b.SetPv(VisualElement.BackgroundColorProperty, PitchVolt.Surface);
            b.SetPv(Button.BorderColorProperty, PitchVolt.Outline);
            b.SetPv(Button.TextColorProperty, PitchVolt.Text);
        }
        SemanticProperties.SetDescription(b, (selected ? "Selected: " : "") + b.Text);
        b.Clicked += async (_, _) =>
        {
            if (!b.IsEnabled) return;
            b.IsEnabled = false;
            try { await onTap(); }
            finally { b.IsEnabled = enabled; }
        };
        return b;
    }

    public static Button TextButton(string text, Func<Task> onTap, PitchVolt.Pair? color = null)
    {
        var b = new Button
        {
            Text = text,
            FontSize = 14,
            FontFamily = "InterSemiBold",
            BackgroundColor = Colors.Transparent,
            Padding = new Thickness(8, 6),
            MinimumHeightRequest = 40,
            BorderWidth = 0,
        };
        b.SetPv(Button.TextColorProperty, color ?? PitchVolt.Primary);
        b.Clicked += async (_, _) =>
        {
            b.IsEnabled = false;
            try { await onTap(); }
            finally { b.IsEnabled = true; }
        };
        return b;
    }

    public static Label Caption(string text, PitchVolt.Pair? color = null, int maxLines = 0)
    {
        var l = new Label { Text = text, FontSize = 12, FontFamily = "Inter", LineBreakMode = maxLines > 0 ? LineBreakMode.TailTruncation : LineBreakMode.WordWrap };
        if (maxLines > 0) l.MaxLines = maxLines;
        l.SetPv(Label.TextColorProperty, color ?? PitchVolt.TextSecondary);
        return l;
    }

    public static Label Overline(string text, PitchVolt.Pair? color = null)
    {
        var l = new Label { Text = text, FontSize = 11, FontFamily = "InterSemiBold", CharacterSpacing = 0.5 };
        l.SetPv(Label.TextColorProperty, color ?? PitchVolt.Primary);
        return l;
    }

    public static Label Strong(string text, double size = 15, int maxLines = 0)
    {
        var l = new Label { Text = text, FontSize = size, FontFamily = "InterSemiBold", LineBreakMode = maxLines > 0 ? LineBreakMode.TailTruncation : LineBreakMode.WordWrap };
        if (maxLines > 0) l.MaxLines = maxLines;
        l.SetPv(Label.TextColorProperty, PitchVolt.Text);
        return l;
    }

    public static Border Card(View content, PitchVolt.Pair? background = null)
    {
        var border = new Border
        {
            Content = content,
            Padding = new Thickness(14, 10),
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 12 },
        };
        border.SetPv(VisualElement.BackgroundColorProperty, background ?? PitchVolt.Surface);
        border.SetPv(Border.StrokeProperty, PitchVolt.Outline);
        return border;
    }

    /// <summary>One team-sheet row: name (+ who answered) and Yes/No/Maybe buttons.</summary>
    public static View PlayerRow(PollRosterEntry player, PollAnswer? current, bool enabled, Func<string, Task> onAnswer)
    {
        var grid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            ColumnSpacing = 8,
            Padding = new Thickness(0, 2),
        };
        var left = new VerticalStackLayout { Spacing = 0, VerticalOptions = LayoutOptions.Center };
        left.Add(Strong(player.Name, 14, 1));
        if (current is not null && !string.IsNullOrWhiteSpace(current.ByName))
            left.Add(Caption(PollLogic.AnswerLabel(current.Answer) + " · " + current.ByName, maxLines: 1));
        grid.Add(left, 0, 0);
        var buttons = new HorizontalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Center };
        foreach (var ans in PollLogic.SheetOptions)
        {
            var a = ans;
            buttons.Add(AnswerButton(a, current?.Answer == a, enabled, () => onAnswer(a), a switch { "yes" => "Yes", "no" => "No", _ => "?" }));
        }
        grid.Add(buttons, 1, 0);
        return grid;
    }
}
