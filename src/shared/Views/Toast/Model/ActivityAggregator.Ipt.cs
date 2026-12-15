#nullable disable
using System;

namespace Bimwright.Ipt.Shared.Views.Toast
{
    // ipt-mcp additions to the card state machine shared with rvt-mcp. Kept out of
    // ActivityAggregator.cs so that file stays a straight copy of the rvt one.
    public sealed partial class ActivityAggregator
    {
        /// <summary>
        /// Feeds one finished command into the card. An agent report (<c>report_task_result</c>) is a row like
        /// rvt-mcp's: delivered, so counted under Success and, when the server saved it (<c>report_id</c>), under
        /// Report with a row that opens it; its title still names the agent's outcome. Returns whether the caller
        /// must post a render.
        /// </summary>
        public bool Record(ToastModel model, bool frameUsable)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            var vm = new McpToastViewModel { Title = model.Title, Summary = model.Summary, Detail = model.Detail };
            if (model.TaskId != null)
                return RecordResult(model.Title, vm.Body, true, null, frameUsable, model.DurationMs, model.ReportId);

            return RecordResult(model.Title, vm.Body, model.Success, model.ThumbnailPath, frameUsable,
                isCapture: model.Command == "capture_view" || model.Command == "capture_sheet", durationMs: model.DurationMs);
        }

        /// <summary>
        /// <see cref="RecordResult(string, string, bool, string, bool, long?, string)"/> for a capture that has no
        /// displayable file (inline <c>capture_view</c>): still counted under Capture, never a thumbnail.
        /// </summary>
        public bool RecordResult(string title, string body, bool success, string imagePath, bool frameUsable,
            bool isCapture, long? durationMs = null)
        {
            lock (_gate)
            {
                var render = RecordResult(title, body, success, imagePath, frameUsable, durationMs);
                if (success && isCapture && string.IsNullOrEmpty(imagePath))
                    _images++;
                return render;
            }
        }
    }
}
