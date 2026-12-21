using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Desktop;

public partial class DirectoryPicker : UserControl
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly StringComparer Alphabet = StringComparer.Create(Russian, true);
    internal sealed record Option(object Value, string Label, int Id)
    {
        public bool MatchesQuery(string query) => Matches(Label, query) ||
            Value is Employee employee && Matches(employee.DepartmentName, query);

        public override string ToString() => Label;
    }

    private Option[] options = [];
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable), typeof(DirectoryPicker),
        new PropertyMetadata(null, (obj, _) => ((DirectoryPicker)obj).MenuPopup.IsOpen = false));
    public static readonly DependencyProperty SelectedItemProperty = DependencyProperty.Register(
        nameof(SelectedItem), typeof(object), typeof(DirectoryPicker),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (obj, e) => ((DirectoryPicker)obj).Caption.Text = e.NewValue as string ?? ""));
    public IEnumerable? ItemsSource
    {
        get => (IEnumerable?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }
    public object? SelectedItem
    {
        get => GetValue(SelectedItemProperty);
        set => SetCurrentValue(SelectedItemProperty, value);
    }

    public DirectoryPicker()
    {
        InitializeComponent();
        Opener.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Down && e.SystemKey != Key.Down) return;
            MenuPopup.IsOpen = true;
            e.Handled = true;
        };
        Results.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler(ChooseRow), true);
        IsVisibleChanged += (_, _) => { if (!IsVisible) MenuPopup.IsOpen = false; };
        IsEnabledChanged += (_, _) => { if (!IsEnabled) MenuPopup.IsOpen = false; };
    }

    internal static Option[] Choices(IEnumerable items) =>
        items.Cast<object>().Select(item => item switch
        {
            Employee e => new Option(e, $"{e.FullName} · ID {e.Id}", e.Id),
            WorkType t => new Option(t, $"{t.Name} · ID {t.Id}", t.Id),
            // The editor and legacy foreign key expect the exact name, never the display label.
            DepartmentOption d => new Option(d.Name, $"{d.Name} · ID {d.Id}", d.Id),
            _ => throw new ArgumentException("Unknown directory item.")
        }).OrderBy(item => item.Label, Alphabet).ToArray();

    internal static bool Matches(string label, string query) =>
        Russian.CompareInfo.IndexOf(label, query, CompareOptions.IgnoreCase) >= 0;

    private void OpenList(object sender, EventArgs e)
    {
        options = Choices(ItemsSource ?? Array.Empty<object>());
        Search.Clear();
        ShowMatches();
        Search.Focus();
    }

    private void CloseList(object sender, EventArgs e)
    {
        // Only release a capture still owned by this closed popup, never the main scrollbar.
        if (!MenuPopup.IsOpen && Mouse.Captured is UIElement owner &&
            (owner == MenuPopup || owner == MenuPopup.Child || MenuPopup.Child.IsAncestorOf(owner)))
            owner.ReleaseMouseCapture();
        Results.ItemsSource = null;
        options = [];
        Search.Clear();
    }

    // Searching never changes the draft or commits a highlighted row.
    private void FilterList(object sender, TextChangedEventArgs e)
    {
        if (MenuPopup.IsOpen) ShowMatches();
    }

    private void ShowMatches()
    {
        string query = Search.Text.Trim();
        Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        // An explicit ID is exact. A prefix match could commit ID 10 instead of ID 1 on Enter.
        var rows = query.Length == 0 ? options :
            query.StartsWith("ID ", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(query.AsSpan(3).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int id)
                ? options.Where(o => o.Id == id).ToArray()
                : options.Where(o => o.MatchesQuery(query)).ToArray();
        Results.ItemsSource = rows;
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var selected = rows.FirstOrDefault(o => Equals(o.Value, SelectedItem)) ?? rows.FirstOrDefault();
        Results.SelectedItem = selected;
        if (selected != null) Results.ScrollIntoView(selected);
    }

    private void ChooseRow(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Results, source) is ListBoxItem { DataContext: Option row })
            Commit(row);
    }

    private void Commit(Option option)
    {
        MenuPopup.IsOpen = false;
        SelectedItem = option.Value;
        Opener.Focus();
    }

    private void NavigateList(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                MenuPopup.IsOpen = false;
                Opener.Focus();
                break;
            case Key.Enter:
                if (Results.SelectedItem is Option row) Commit(row);
                break;
            case Key.Up or Key.Down when Results.Items.Count > 0:
                Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, Results.Items.Count - 1);
                Results.ScrollIntoView(Results.SelectedItem);
                break;
            default: return;
        }
        e.Handled = true;
    }
}
