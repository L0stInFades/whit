using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using System.Runtime.InteropServices;
using Windows.System;
using Windows.UI.ViewManagement;

namespace Whit;

sealed partial class Browser
{
    sealed partial class Submenu : MenuFlyoutItem
    {
        internal readonly MenuFlyoutPresenter Choices = new();
        internal readonly MenuFlyout ParentMenu;
        readonly Popup popup = new() { DesiredPlacement = PopupPlacementMode.RightEdgeAlignedTop, ShouldConstrainToRootBounds = false };
        readonly UISettings settings = new();
        readonly DispatcherTimer hover = new();
        Storyboard? motion;
        bool expanded, rowHovered;
        uint? pressed;

        internal Submenu(MenuFlyout parent, string label, string glyph)
        {
            ParentMenu = parent;
            Text = label;
            Icon = Browser.Icon(glyph);
            KeyboardAcceleratorTextOverride = "›";
            popup.Child = Choices;
            popup.PlacementTarget = this;
            hover.Interval = TimeSpan.FromMilliseconds(SystemParametersInfo(0x006A, 0, out uint delay, 0) != 0 ? Math.Max(1, delay) : 400);
            hover.Tick += (_, _) => SetExpanded(rowHovered);
            Choices.PointerEntered += (_, _) => hover.Stop();
            Choices.PointerExited += (_, _) => { if (!rowHovered) hover.Start(); };
            Choices.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is not (VirtualKey.Escape or VirtualKey.Left)) return;
                e.Handled = true;
                SetExpanded(false);
                Focus(FocusState.Keyboard);
            };
            parent.Closing += (_, _) =>
            {
                hover.Stop();
                pressed = null;
                rowHovered = expanded = false;
                motion?.Stop();
                popup.IsOpen = false;
            };
        }

        void SetExpanded(bool open)
        {
            hover.Stop();
            if (expanded == open || !IsLoaded || !IsEnabled) return;
            double from = popup.IsOpen ? Choices.Opacity : 0;
            expanded = open;
            if (FrameworkElementAutomationPeer.FromElement(this) is Peer peer)
                peer.RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty,
                    open ? ExpandCollapseState.Collapsed : ExpandCollapseState.Expanded,
                    open ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed);
            motion?.Stop();
            if (open)
            {
                foreach (var other in ParentMenu.Items.OfType<Submenu>())
                    if (other != this) other.SetExpanded(false);
                popup.XamlRoot = XamlRoot;
                popup.IsOpen = true;
            }
            Choices.IsHitTestVisible = open;
            Choices.Opacity = open ? 1 : 0;
            if (!settings.AnimationsEnabled) { popup.IsOpen = open; return; }
            var fade = new DoubleAnimation { From = from, To = Choices.Opacity, Duration = FastMotion };
            Storyboard.SetTarget(fade, Choices);
            Storyboard.SetTargetProperty(fade, "Opacity");
            motion = new Storyboard();
            motion.Children.Add(fade);
            var current = motion;
            motion.Completed += (_, _) =>
            {
                if (motion != current) return;
                if (!expanded) popup.IsOpen = false;
                current.Stop();
                motion = null;
            };
            motion.Begin();
        }

        protected override void OnPointerEntered(PointerRoutedEventArgs e)
        {
            base.OnPointerEntered(e);
            rowHovered = true;
            hover.Stop();
            if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch && !expanded) hover.Start();
        }

        protected override void OnPointerExited(PointerRoutedEventArgs e)
        {
            hover.Stop();
            rowHovered = false;
            if (expanded) hover.Start();
            pressed = null;
            base.OnPointerExited(e);
        }

        protected override void OnPointerPressed(PointerRoutedEventArgs e)
        {
            hover.Stop();
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            pressed = e.Pointer.PointerId;
            e.Handled = true;
        }

        protected override void OnPointerReleased(PointerRoutedEventArgs e)
        {
            if (pressed != e.Pointer.PointerId) return;
            pressed = null;
            SetExpanded(!expanded);
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyRoutedEventArgs e)
        {
            if (e.Key is not (VirtualKey.Enter or VirtualKey.Space or VirtualKey.Right)) { base.OnKeyDown(e); return; }
            hover.Stop();
            SetExpanded(true);
            if (Choices.Items.FirstOrDefault() is Control first) first.Focus(FocusState.Keyboard);
            e.Handled = true;
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
        private static partial int SystemParametersInfo(uint action, uint param, out uint value, uint flags);

        sealed partial class Peer(Submenu item) : FrameworkElementAutomationPeer(item), IExpandCollapseProvider
        {
            protected override object GetPatternCore(PatternInterface pattern) =>
                pattern == PatternInterface.ExpandCollapse ? this : base.GetPatternCore(pattern);
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.MenuItem;
            public ExpandCollapseState ExpandCollapseState => item.expanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
            public void Expand() => item.SetExpanded(true);
            public void Collapse() => item.SetExpanded(false);
        }
    }
}
