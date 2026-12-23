using Bimwright.Ipt.Shared.Views.Toast;
using Xunit;

namespace Bimwright.Ipt.Tests
{
    public sealed class ToastPlacementTests
    {
        [Theory]
        [InlineData(false, false, 116, 272)]
        [InlineData(true, false, 768, 272)]
        [InlineData(false, true, 116, 883)]
        [InlineData(true, true, 768, 883)]
        public void Four_corners_preserve_owner_relative_margin_and_clear_the_ribbon_tabs(bool right, bool bottom, double left, double top)
        {
            var card = ToastPlacement.Anchor(new ToastBounds(100, 200, 1000, 800), 316, 101, new ToastPositionOptions(right, bottom));
            Assert.Equal(left, card.Left);
            Assert.Equal(top, card.Top);
        }

        [Fact]
        public void Default_position_is_top_left_below_the_ribbon_tab_row()
        {
            var card = ToastPlacement.Anchor(new ToastBounds(0, 0, 1920, 1080), 316, 101, new ToastPositionOptions());
            Assert.Equal(16, card.Left);
            Assert.Equal(72, card.Top);
        }

        [Fact]
        public void Offset_tracks_owner_and_corner_change_clears_it_but_drag_off_keeps_it()
        {
            var options = new ToastPositionOptions(offsetX: 45, offsetY: 60, dragEnabled: true);
            var card = ToastPlacement.Anchor(new ToastBounds(-1920, 0, 1920, 1080), 316, 101, options);
            Assert.Equal(-1859, card.Left);
            Assert.Equal(132, card.Top);
            Assert.True(options.WithDrag(false).HasOffset);
            // Drag off ignores the offset without discarding it.
            Assert.Equal(-1904, ToastPlacement.Anchor(new ToastBounds(-1920, 0, 1920, 1080), 316, 101, options.WithDrag(false)).Left);
            Assert.True(options.WithCorner(false, false).HasOffset);
            Assert.False(options.WithCorner(true, false).HasOffset);
            Assert.False(options.WithOffset(null, null).HasOffset);
        }

        [Theory]
        [InlineData(double.NaN, 1)]
        [InlineData(1, double.PositiveInfinity)]
        [InlineData(double.NegativeInfinity, 1)]
        public void Invalid_offsets_are_ignored(double x, double y) =>
            Assert.False(new ToastPositionOptions(offsetX: x, offsetY: y).HasOffset);

        [Fact]
        public void A_half_specified_offset_is_ignored()
        {
            Assert.False(new ToastPositionOptions(offsetX: 5).HasOffset);
            Assert.False(new ToastPositionOptions(offsetY: 5).HasOffset);
        }

        [Fact]
        public void Monitor_removal_and_oversized_cards_have_finite_clamped_positions()
        {
            var work = new ToastBounds(0, 0, 1200, 700);
            var card = ToastPlacement.Clamp(new ToastBounds(-2000, 1200, 316, 258), work);
            Assert.Equal(0, card.Left);
            Assert.Equal(442, card.Top);
            var oversized = ToastPlacement.Clamp(new ToastBounds(double.NaN, double.PositiveInfinity, 2000, 900), work);
            Assert.Equal(0, oversized.Left);
            Assert.Equal(0, oversized.Top);
        }

        [Theory]
        [InlineData(16, 157, false)]
        [InlineData(300, 157, false)] // the middle of the screen: there is room below
        [InlineData(442, 157, false)] // exactly enough room below
        [InlineData(443, 157, true)]  // one short
        [InlineData(570, 157, true)]
        [InlineData(280, 400, false)] // neither side has room: the larger one, below
        [InlineData(320, 400, true)]  // neither side has room: the larger one, above
        public void Card_opens_upward_only_when_the_extra_height_does_not_fit_below(double top, double extra, bool expected) =>
            Assert.Equal(expected, ToastPlacement.GrowUp(new ToastBounds(16, top, 316, 101), new ToastBounds(0, 0, 1200, 700), extra));

        [Fact]
        public void Drag_threshold_does_not_turn_a_click_into_a_drag()
        {
            Assert.False(ToastPlacement.DragThreshold(3, -3, 4, 4));
            Assert.True(ToastPlacement.DragThreshold(4, 0, 4, 4));
            Assert.True(ToastPlacement.DragThreshold(0, -4, 4, 4));
        }

        // Multi-monitor drag (rvt-mcp parity): the card stays on the monitor that holds it and falls back to the
        // primary work area when a saved monitor is gone.
        [Fact]
        public void NearestWorkArea_selects_the_monitor_holding_the_card_and_falls_back_when_unplugged()
        {
            var left = new ToastBounds(-1920, 0, 1920, 1040);
            var primary = new ToastBounds(0, 0, 1920, 1040);
            var right = new ToastBounds(1920, 0, 2560, 1400);
            var monitors = new[] { left, primary, right };

            Assert.Equal(left.Left, ToastPlacement.NearestWorkArea(new ToastBounds(-1200, 120, 324, 98), monitors, primary).Left);
            Assert.Equal(right.Left, ToastPlacement.NearestWorkArea(new ToastBounds(2400, 200, 324, 98), monitors, primary).Left);

            // Secondary monitor unplugged: a card saved at X=2400 falls back to the primary and clamps inside it.
            var fallback = ToastPlacement.NearestWorkArea(new ToastBounds(2400, 200, 324, 98), new[] { primary }, primary);
            Assert.Equal(primary.Left, fallback.Left);
            var clamped = ToastPlacement.Clamp(new ToastBounds(2400, 200, 324, 98), fallback);
            Assert.Equal(1920 - 324, clamped.Left);
            Assert.Equal(200, clamped.Top);
        }

        [Fact]
        public void ClampToMonitors_glides_across_touching_bezels_and_blocks_L_shaped_dead_corners()
        {
            var primary = new ToastBounds(0, 0, 1920, 1080);
            var shorterRight = new ToastBounds(1920, 0, 1280, 720);
            var monitors = new[] { primary, shorterRight };

            // Inside the shared height (Y 300..398 <= 720) the card may straddle the bezel.
            var acrossBezel = ToastPlacement.ClampToMonitors(new ToastBounds(1800, 300, 324, 98), monitors, primary, pointerX: 1910, pointerY: 340);
            Assert.Equal((1800d, 300d), (acrossBezel.Left, acrossBezel.Top));

            // Fully on the right monitor: it stays there.
            var onRight = ToastPlacement.ClampToMonitors(new ToastBounds(2200, 300, 324, 98), monitors, primary, pointerX: 2300, pointerY: 340);
            Assert.Equal((2200d, 300d), (onRight.Left, onRight.Top));

            // Below the right monitor's bottom (Y 850..948 > 720): no entry into the dead corner right of the primary.
            var deadCorner = ToastPlacement.ClampToMonitors(new ToastBounds(1850, 850, 324, 98), monitors, primary, pointerX: 1900, pointerY: 890);
            Assert.Equal((1920d - 324, 850d), (deadCorner.Left, deadCorner.Top));

            // On the right monitor past its bottom: clamped to that bottom.
            var rightBottom = ToastPlacement.ClampToMonitors(new ToastBounds(2200, 700, 324, 98), monitors, primary, pointerX: 2300, pointerY: 710);
            Assert.Equal((2200d, 720d - 98), (rightBottom.Left, rightBottom.Top));
        }

        [Fact]
        public void ClampToMonitors_supports_negative_left_and_stacked_top_monitors()
        {
            var left = new ToastBounds(-1920, 0, 1920, 1080);
            var primary = new ToastBounds(0, 0, 1920, 1080);
            var top = new ToastBounds(0, -1080, 1920, 1080);
            var monitors = new[] { left, primary, top };

            var movedLeft = ToastPlacement.ClampToMonitors(new ToastBounds(-1500, 200, 324, 98), monitors, primary, pointerX: -1400, pointerY: 240);
            Assert.Equal((-1500d, 200d), (movedLeft.Left, movedLeft.Top));
            var movedTop = ToastPlacement.ClampToMonitors(new ToastBounds(400, -600, 324, 98), monitors, primary, pointerX: 500, pointerY: -560);
            Assert.Equal((400d, -600d), (movedTop.Left, movedTop.Top));
        }

        [Fact]
        public void ClampToMonitors_with_no_monitor_list_clamps_to_the_fallback_work_area()
        {
            var primary = new ToastBounds(0, 0, 1920, 1080);
            var card = ToastPlacement.ClampToMonitors(new ToastBounds(5000, -40, 324, 98), Array.Empty<ToastBounds>(), primary);
            Assert.Equal((1920d - 324, 0d), (card.Left, card.Top));
        }
    }
}
