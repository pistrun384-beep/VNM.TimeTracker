using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VNM.TimeTracker.Application;
using VNM.TimeTracker.Desktop;
using VNM.TimeTracker.Domain;

internal static partial class Program
{
    private static async Task ExercisePicker(MainWindow window, DirectoryPicker picker, string query,
        object first, object second, MainViewModel model)
    {
        async Task Open()
        {
            picker.Opener.BringIntoView();
            await Layout(window);
            picker.MenuPopup.IsOpen = true;
            await Layout(window);
            picker.Search.Text = query;
            await Layout(window);
            Require(picker.Results.Items.Count == 2, "Filtered " + query);
        }

        void KeyPress(Key key)
        {
            picker.Search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(picker.Search), Environment.TickCount, key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        }

        await Open();
        var row = (ListBoxItem)picker.Results.ItemContainerGenerator.ContainerFromIndex(1);
        row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = Mouse.MouseUpEvent });
        await Layout(window);
        Require(!picker.MenuPopup.IsOpen && Equals(picker.SelectedItem, second), "Mouse selects second " + query);

        await Open();
        KeyPress(Key.Up);
        KeyPress(Key.Down);
        Require(picker.Results.SelectedIndex == 1, "Down " + query);
        KeyPress(Key.Up);
        KeyPress(Key.Enter);
        await Layout(window);
        Require(!picker.MenuPopup.IsOpen && Equals(picker.SelectedItem, first), "Enter selects first " + query);

        await Open();
        picker.Search.Text = query.ToUpperInvariant();
        KeyPress(Key.Down);
        Require(picker.Results.SelectedIndex == 1, "Highlight before Esc " + query);
        KeyPress(Key.Escape);
        await Layout(window);
        Require(!picker.MenuPopup.IsOpen && Equals(picker.SelectedItem, first) &&
            model.TaskName == "Черновик" && model.Hours == "3,5", "Escape preserves selection and draft " + query);
        await Open();
        KeyPress(Key.Down);
        KeyPress(Key.Enter);
        await Layout(window);
        Require(Equals(picker.SelectedItem, second), "Enter selects second " + query);
    }

    private static async Task CheckReviewRequests(MainWindow window, App app)
    {
        var order = new Order("A", "КД", "Проверка прокрутки", false);
        var day = new DateOnly(2026, 12, 10);
        var rows = Enumerable.Range(1, 60).Select(i => new ReportRow(
            new Work(i, "Проверка длинного наименования " + i, 1, 0, "A", 1, WorkState.InProgress, day, null),
            "Иванов Иван Иванович", "Отдел А", "Сверка")).ToArray();
        rows[0] = rows[0] with { Work = rows[0].Work with
            { State = WorkState.Completed, Hours = 2.5m, Finished = day.AddDays(1) } };
        rows[2] = rows[2] with { Work = rows[2].Work with { State = WorkState.Paused } };
        rows[3] = rows[3] with { Work = rows[3].Work with { State = WorkState.Cancelled, Finished = day } };
        var service = new TestServices([new(order, rows, 2.5m)])
        {
            TaskTypes = [new(1, "Сверка"), new(2, "Сверка"), new(3, "Анализ")]
        };
        service.Staff = [service.Staff[0], service.Staff[0] with { Id = 4 }, service.Staff[1] with { Id = 8, FullName = "Другой" }];
        var model = new MainViewModel(service, service, service, service, service, service) { RoleIndex = 1 };
        await model.RefreshCommand.ExecuteAsync(null);
        model.NavigateCommand.Execute("workspace");
        window.DataContext = model;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        model.TaskName = "Черновик";
        model.Hours = "3,5";
        await Layout(window);
        var staff = (DirectoryPicker)window.FindName("EmployeeList");
        var types = (DirectoryPicker)window.FindName("TypeList");
        var departments = (DirectoryPicker)window.FindName("DepartmentList");
        await ExercisePicker(window, departments, "отдел", "Отдел А", "Отдел Б", model);
        Require(model.Department == "Отдел Б", "Department reaches draft");
        await ExercisePicker(window, staff, "инженер а", service.Staff[0], service.Staff[1], model);
        await ExercisePicker(window, types, "свер", service.TaskTypes[0], service.TaskTypes[1], model);
        Require(((TextBlock)window.FindName("EmployeeIdentity")).Text.Contains("ID 4") &&
            ((TextBlock)window.FindName("TypeIdentity")).Text == "ID 2", "Selected identities visible");
        await model.AddCommand.ExecuteAsync(null);
        Require(service.LastInput is { Value.EmployeeId: 4, Value.WorkTypeId: 2 }, "Identical labels save the selected IDs");

        service.PendingReport = Task.FromResult<IReadOnlyList<OrderReport>>([new(order, [rows[0]], 2.5m)]);
        var journal = (DataGrid)window.FindName("Journal");
        var workspace = (ScrollViewer)window.FindName("WorkspaceScroll");
        var action = (Button)window.FindName("EditSelectedWork");
        var heading = (TextBlock)window.FindName("JournalHeading");
        Require(journal.Columns.All(c => !Equals(c.Header, "Действия")), "No row action column");
        window.WindowState = WindowState.Normal;
        window.Width = 1320;
        await Layout(window);
        foreach (bool dark in new[] { false, true })
        {
            app.ApplyTheme(dark);
            foreach (int role in new[] { 0, 2, 1 })
            {
                model.RoleIndex = role;
                await model.RoleChange;
                await Layout(window);
                if (role == 2)
                {
                    model.Summary.SelectAllCommand.Execute(null);
                    await Layout(window);
                    var export = (Button)window.FindName("ExportButton");
                    export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Layout(window);
                    Require(export.ContextMenu.IsOpen && export.ContextMenu.Items.Cast<MenuItem>()
                        .Select(i => i.Tag).SequenceEqual(new object[] { ".json", ".xml" }), "Explicit export formats");
                    export.ContextMenu.IsOpen = false;
                }
                journal.ScrollIntoView(journal.Items[0]);
                await Layout(window);
                Require(action.Visibility == (role == 1 ? Visibility.Visible : Visibility.Collapsed), "Header button by role");
                Require(Descendants<DataGridColumnHeader>(journal).Where(h => h.Column != null).All(h =>
                    h.HorizontalContentAlignment == HorizontalAlignment.Center &&
                    h.VerticalContentAlignment == VerticalAlignment.Center), "Centered column headers");
                var viewport = Descendants<ScrollViewer>(journal).First();
                viewport.ScrollToRightEnd();
                await Layout(window);
                var firstRow = (DataGridRow)journal.ItemContainerGenerator.ContainerFromIndex(0);
                var fields = Descendants<TextBlock>(firstRow).ToArray();
                Require(fields.Length >= 7 && fields.Where(t => t.IsVisible).All(t => t.TextAlignment == TextAlignment.Center),
                    "Centered journal texts for role " + role);
                if (Environment.GetEnvironmentVariable("RUNNER_TEMP") is string temp)
                {
                    var folder = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(temp, "desktop-ui"));
                    foreach (int dpi in new[] { 96, 144 })
                    {
                        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(journal.ActualWidth * dpi / 96),
                            (int)Math.Ceiling(journal.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
                        var visual = new DrawingVisual();
                        // Hidden grid children can extend beyond the viewport in short journals.
                        var bounds = new Rect(journal.RenderSize);
                        var brush = new VisualBrush(journal)
                        {
                            ViewboxUnits = BrushMappingMode.Absolute,
                            Viewbox = new Rect((Point)VisualTreeHelper.GetOffset(journal), journal.RenderSize)
                        };
                        using (var context = visual.RenderOpen())
                            context.DrawRectangle(brush, null, bounds);
                        bitmap.Render(visual);
                        var png = new PngBitmapEncoder();
                        png.Frames.Add(BitmapFrame.Create(bitmap));
                        using var file = System.IO.File.Create(System.IO.Path.Combine(folder.FullName,
                            $"journal-{role}-{(dark ? "dark" : "light")}-{dpi}.png"));
                        png.Save(file);
                    }
                }
            }
        }
        window.Width = window.MinWidth;
        await Layout(window);
        journal.SelectedIndex = -1;
        await Layout(window);
        Require(!action.IsEnabled && action.CommandParameter == null, "No edit without selection");
        foreach (int index in new[] { 1, 0, 2, 3, 1 })
        {
            journal.SelectedIndex = index;
            await Layout(window);
            Require(action.IsEnabled == (index is 1 or 2) && Equals(action.CommandParameter, rows[index].Work.Id),
                "Edit follows selected work and state " + index);
        }
        journal.ScrollIntoView(journal.Items[1]);
        await Layout(window);
        var narrowViewer = Descendants<ScrollViewer>(journal).First(v => v.ScrollableHeight > 0);
        narrowViewer.ScrollToRightEnd();
        await Layout(window);
        var horizontal = Descendants<ScrollBar>(narrowViewer).First(b => b.Orientation == Orientation.Horizontal);
        Require(horizontal.IsVisible && horizontal.ActualWidth > 200 && horizontal.ActualHeight >= 10 &&
            narrowViewer.HorizontalOffset > 0, "Full horizontal scrollbar at minimum width");
        var period = Descendants<TextBlock>(journal).First(t => t.Text == "10.12.2026 → 11.12.2026");
        var probe = new TextBlock { Text = period.Text, FontSize = period.FontSize, FontFamily = period.FontFamily };
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Require(period.ActualWidth >= probe.DesiredSize.Width, "Unclipped dates at minimum width");
        var buttonCenter = action.TranslatePoint(new Point(action.ActualWidth / 2, action.ActualHeight / 2), window);
        var titleCenter = heading.TranslatePoint(new Point(0, heading.ActualHeight / 2), window);
        var journalRight = journal.TranslatePoint(new Point(journal.ActualWidth, 0), window);
        Require(action.IsVisible && action.IsEnabled && Math.Abs(buttonCenter.Y - titleCenter.Y) < 2 &&
            Math.Abs(buttonCenter.X + action.ActualWidth / 2 - journalRight.X) < 2,
            "Edit stays at the right of the journal heading after horizontal scroll");

        staff.MenuPopup.IsOpen = true;
        await Layout(window);
        staff.MenuPopup.IsOpen = false;
        await model.RefreshCommand.ExecuteAsync(null);
        await Layout(window);
        Require(workspace.IsEnabled && !staff.MenuPopup.IsOpen && !staff.Results.IsMouseCaptureWithin,
            "No stale picker capture after close and refresh");
        var inner = Descendants<ScrollViewer>(journal).First(v => v.ScrollableHeight > 0);
        workspace.ScrollToVerticalOffset(workspace.ScrollableHeight / 2);
        inner.ScrollToVerticalOffset(9);
        await Layout(window);
        var outerOffset = workspace.VerticalOffset;
        var innerOffset = inner.VerticalOffset;
        Require(outerOffset > 0 && innerOffset > 0, "Scrolled workspace and grid");
        await model.RefreshCommand.ExecuteAsync(null);
        await Layout(window);
        await Layout(window);
        Require(Math.Abs(workspace.VerticalOffset - outerOffset) < 1 &&
            Math.Abs(inner.VerticalOffset - innerOffset) < 1, "Refresh retains workspace and grid position");
        Console.WriteLine("OK: workspace and journal scroll restored");
        inner.ScrollToTop();
        await Layout(window);
        var before = workspace.VerticalOffset;
        bool Wheel(int delta)
        {
            var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
                { RoutedEvent = Mouse.PreviewMouseWheelEvent };
            inner.RaiseEvent(args);
            return args.Handled;
        }
        Require(!Wheel(-120), "Inner scroll retains wheel away from boundary");
        Require(Wheel(120), "Upper boundary forwards wheel");
        await Layout(window);
        Require(workspace.VerticalOffset < before, "Workspace scrolls up");
        inner.ScrollToBottom();
        await Layout(window);
        before = workspace.VerticalOffset;
        Require(Wheel(-120), "Lower boundary forwards wheel");
        await Layout(window);
        Require(workspace.VerticalOffset > before, "Workspace scrolls down");
        workspace.ScrollToTop();
        await Layout(window);
        var bar = Descendants<ScrollBar>(workspace).First(b => b.TemplatedParent == workspace && b.Orientation == Orientation.Vertical);
        var thumb = ((Track)bar.Template.FindName("PART_Track", bar)).Thumb;
        thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        thumb.RaiseEvent(new DragDeltaEventArgs(0, 20) { RoutedEvent = Thumb.DragDeltaEvent });
        thumb.RaiseEvent(new DragCompletedEventArgs(0, 20, false) { RoutedEvent = Thumb.DragCompletedEvent });
        await Layout(window);
        Require(workspace.VerticalOffset > 0, "Workspace thumb works after refresh");
        Console.WriteLine("OK: three directory pickers, duplicate IDs, keyboard, mouse, role actions, scroll boundaries and thumb.");
    }
}
