using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Whit;

sealed partial class Browser
{
    readonly record struct ClosingSlot(TabViewItem Item, double InitialWidth, long Start);
    readonly List<ClosingSlot> closingSlots = [];
    ListView? tabList;
    double tabBudget, listGutters, liveWidth, minTabWidth = 100, maxTabWidth = 240, mouseWidth = double.PositiveInfinity;
    bool pointerInTabs;

    void ConfigureTabLayout(Grid drag)
    {
        Grid? columns = null;
        ItemsPresenter? presenter = null;
        tabs.Loaded += (_, _) =>
        {
            columns = TemplatePart<Grid>(tabs, "TabContainerGrid");
            if (TemplatePart<ListView>(tabs, "TabListView") is { } list)
            {
                tabList = list;
                // Removing a zero-width slot must not start a second add/delete transition.
                list.ItemContainerTransitions = new() { new ReorderThemeTransition() };
                presenter = TemplatePart<ItemsPresenter>(list, "TabsItemsPresenter");
            }
            if (Application.Current.Resources.TryGetValue("TabViewItemMinWidth", out var min) && min is double lower) minTabWidth = lower;
            if (Application.Current.Resources.TryGetValue("TabViewItemMaxWidth", out var max) && max is double upper) maxTabWidth = upper;
            MeasureBudget(null, EventArgs.Empty);
        };
        tabs.LayoutUpdated += MeasureBudget;
        tabs.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler((_, _) => pointerInTabs = true), true);
        tabs.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, e) =>
        {
            var p = e.GetCurrentPoint(tabs).Position;
            if (p.X >= 0 && p.X < tabs.ActualWidth && p.Y >= 0 && p.Y < tabs.ActualHeight) return;
            pointerInTabs = false;
            if (double.IsFinite(mouseWidth)) UnlockTabWidths();
        }), true);
        Closed += (_, _) => tabs.LayoutUpdated -= MeasureBudget;

        void MeasureBudget(object? sender, object args)
        {
            if (closed || columns is null || root.XamlRoot is not { } xaml || xaml.Size.Width <= 0) return;
            var parts = columns.ColumnDefinitions;
            double gutters = tabs.Padding.Left + tabs.Padding.Right
                + ((presenter?.Header as FrameworkElement)?.ActualWidth ?? 0)
                + ((presenter?.Footer as FrameworkElement)?.ActualWidth ?? 0);
            double room = xaml.Size.Width - tabs.Margin.Left - tabs.Margin.Right
                - parts[0].ActualWidth - parts[2].ActualWidth - drag.MinWidth - gutters;
            if (room == tabBudget && gutters == listGutters) return;
            listGutters = gutters;
            tabBudget = room;
            UnlockTabWidths();
        }
    }

    static T? TemplatePart<T>(Control control, string name) where T : FrameworkElement =>
        VisualTreeHelper.GetChildrenCount(control) > 0 && VisualTreeHelper.GetChild(control, 0) is FrameworkElement template
            ? template.FindName(name) as T : null;

    void TabInserted(TabViewItem item)
    {
        UnlockTabWidths();
        SetSlotWidth(item, liveWidth);
    }

    void UnlockTabWidths()
    {
        mouseWidth = double.PositiveInfinity;
        FitLiveTabs();
    }

    void FitLiveTabs()
    {
        if (documents.Count == 0) return;
        double exiting = 0;
        foreach (var slot in closingSlots) exiting += slot.Item.MinWidth;
        double width = tabBudget > 0 ? Math.Clamp((tabBudget - exiting) / documents.Count, minTabWidth, maxTabWidth) : maxTabWidth;
        double scale = tabs.XamlRoot?.RasterizationScale ?? 1;
        width = Math.Min(mouseWidth, Math.Floor(width * scale) / scale);
        if (tabList is not null && tabBudget > 0)
        {
            double viewport = exiting + documents.Count * width > tabBudget ? listGutters + tabBudget : double.NaN;
            if (!tabList.Width.Equals(viewport)) tabList.Width = viewport;
        }
        if (width == liveWidth) return;
        liveWidth = width;
        foreach (var item in documents.Keys) SetSlotWidth(item, width);
    }

    static void SetSlotWidth(TabViewItem item, double width) => item.MinWidth = item.MaxWidth = width;

    void CloseHeader(TabViewItem item, bool fromStrip)
    {
        mouseWidth = fromStrip && pointerInTabs ? liveWidth : double.PositiveInfinity;
        if (!systemColors.AnimationsEnabled || !item.IsLoaded || item.ActualWidth <= 0)
        {
            RemoveSlot(item);
            FitLiveTabs();
            return;
        }
        item.IsEnabled = false;
        closingSlots.Add(new(item, item.ActualWidth, Stopwatch.GetTimestamp()));
        if (closingSlots.Count == 1) CompositionTarget.Rendering += AdvanceTabLayout;
    }

    void AdvanceTabLayout(object? sender, object args)
    {
        long now = Stopwatch.GetTimestamp();
        for (int i = closingSlots.Count - 1; i >= 0; i--)
        {
            var slot = closingSlots[i];
            double t = Math.Min(1, Stopwatch.GetElapsedTime(slot.Start, now) / FastMotion);
            double remaining = 1 - t * t * (3 - 2 * t);
            SetSlotWidth(slot.Item, slot.InitialWidth * remaining);
            slot.Item.Opacity = remaining;
            if (t < 1) continue;
            closingSlots.RemoveAt(i);
            RemoveSlot(slot.Item);
        }
        FitLiveTabs();
        if (closingSlots.Count == 0) CompositionTarget.Rendering -= AdvanceTabLayout;
    }

    void RemoveSlot(TabViewItem item)
    {
        tabs.TabItems.Remove(item);
        if (closingBackdrop is { } old && old.Item == item) _ = ReleaseAfterCommit(old);
    }

    void StopTabLayout()
    {
        CompositionTarget.Rendering -= AdvanceTabLayout;
        closingSlots.Clear();
    }
}
