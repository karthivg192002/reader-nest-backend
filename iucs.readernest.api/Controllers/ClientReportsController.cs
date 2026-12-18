using System.Security.Claims;
using ClosedXML.Excel;
using iucs.readernest.api.Auth;
using iucs.readernest.application.Dto.Reports;
using iucs.readernest.application.Services;
using iucs.readernest.domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace iucs.readernest.api.Controllers
{
    /// <summary>
    /// Client-requested, read-only additions: month-wise Enrolled Students Excel, teacher-wise
    /// demo Excel, and a teacher's own full payout breakdown. Separate routes -- no existing
    /// endpoint is changed.
    /// </summary>
    [ApiController]
    public class ClientReportsController : ControllerBase
    {
        private const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
        private readonly IClientReportsService _service;

        public ClientReportsController(IClientReportsService service)
        {
            _service = service;
        }

        /// <summary>Paid, enrolled children whose first payment fell in the month: Age, Name, Email, Contact, City.</summary>
        [HttpGet("api/reports/enrolled-students/{year:int}/{month:int}")]
        [HasPermission(PermissionModule.ReportsAnalytics, PermissionAction.View)]
        public async Task<ActionResult<IReadOnlyList<EnrolledStudentRowDto>>> EnrolledStudents(int year, int month, CancellationToken ct)
            => Ok(await _service.GetEnrolledStudentsAsync(year, month, ct));

        [HttpGet("api/reports/enrolled-students/{year:int}/{month:int}/xlsx")]
        [HasPermission(PermissionModule.ReportsAnalytics, PermissionAction.View)]
        public async Task<IActionResult> EnrolledStudentsXlsx(int year, int month, CancellationToken ct)
        {
            var rows = await _service.GetEnrolledStudentsAsync(year, month, ct);
            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add("Enrolled Students");
            var headers = new[] { "Age", "Name", "Email ID", "Contact Number", "Location / City" };
            for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
            for (var r = 0; r < rows.Count; r++)
            {
                var row = rows[r];
                if (row.Age is { } age) ws.Cell(r + 2, 1).Value = age;
                ws.Cell(r + 2, 2).SetValue(row.ChildName);
                ws.Cell(r + 2, 3).SetValue(row.Email);
                ws.Cell(r + 2, 4).SetValue(row.Phone); // text, so leading 0 / + survive
                ws.Cell(r + 2, 5).SetValue(row.City);
            }
            Style(ws, headers.Length);
            return File(Save(wb), XlsxType, $"enrolled-students-{year}-{month:00}.xlsx");
        }

        /// <summary>Teacher-wise demos for a month (Summary + Details), counted per demo session.</summary>
        [HttpGet("api/reports/teacher-demos/{year:int}/{month:int}/xlsx")]
        [HasPermission(PermissionModule.ReportsAnalytics, PermissionAction.View)]
        public async Task<IActionResult> TeacherDemosXlsx(int year, int month, CancellationToken ct)
        {
            var sheet = await _service.GetTeacherDemoSheetAsync(year, month, ct);
            using var wb = new XLWorkbook();

            var s = wb.Worksheets.Add("Summary");
            var sh = new[] { "Teacher", "Total demos scheduled", "Conducted", "Teacher no-show", "Student no-show", "Cancelled / Rescheduled", "Not held yet", "Marked missed but recording exists (teacher no-show ones count as Conducted)" };
            for (var c = 0; c < sh.Length; c++) s.Cell(1, c + 1).Value = sh[c];
            for (var r = 0; r < sheet.Summary.Count; r++)
            {
                var x = sheet.Summary[r];
                s.Cell(r + 2, 1).SetValue(x.TeacherName);
                s.Cell(r + 2, 2).Value = x.TotalScheduled;
                s.Cell(r + 2, 3).Value = x.Conducted;
                s.Cell(r + 2, 4).Value = x.TeacherNoShow;
                s.Cell(r + 2, 5).Value = x.StudentNoShow;
                s.Cell(r + 2, 6).Value = x.CancelledOrRescheduled;
                s.Cell(r + 2, 7).Value = x.Other;
                s.Cell(r + 2, 8).Value = x.MarkedMissedButRecorded;
            }
            Style(s, sh.Length);

            var d = wb.Worksheets.Add("Details");
            var dh = new[] { "Teacher", "Demo date & time", "Student", "Status", "Recorded minutes" };
            for (var c = 0; c < dh.Length; c++) d.Cell(1, c + 1).Value = dh[c];
            for (var r = 0; r < sheet.Details.Count; r++)
            {
                var x = sheet.Details[r];
                d.Cell(r + 2, 1).SetValue(x.TeacherName);
                d.Cell(r + 2, 2).SetValue(x.DateTimeLabel);
                d.Cell(r + 2, 3).SetValue(x.StudentName);
                d.Cell(r + 2, 4).SetValue(x.Status);
                d.Cell(r + 2, 5).Value = x.RecordedMinutes;
            }
            Style(d, dh.Length);
            return File(Save(wb), XlsxType, $"teacher-demos-{year}-{month:00}.xlsx");
        }

        /// <summary>The signed-in teacher's own month: sessions, payable sessions, additions, deductions and reasons.</summary>
        [HttpGet("api/payouts/mine/breakdown")]
        [Authorize(Roles = nameof(UserRole.Teacher))]
        public async Task<ActionResult<MyPayoutBreakdownDto>> MyBreakdown([FromQuery] int? year, [FromQuery] int? month, CancellationToken ct)
        {
            var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            return Ok(await _service.GetMyPayoutBreakdownAsync(userId, year, month, ct));
        }

        private static void Style(IXLWorksheet ws, int columns)
        {
            ws.Row(1).Style.Font.Bold = true;
            ws.Columns(1, columns).AdjustToContents();
            ws.SheetView.FreezeRows(1);
        }

        private static byte[] Save(XLWorkbook wb)
        {
            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return ms.ToArray();
        }
    }
}
