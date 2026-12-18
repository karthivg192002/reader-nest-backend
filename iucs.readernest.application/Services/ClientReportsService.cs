using System.Text.Json;
using iucs.readernest.application.Common;
using iucs.readernest.application.Common.Exceptions;
using iucs.readernest.application.Dto.Reports;
using iucs.readernest.application.Helper;
using iucs.readernest.domain.Entities.Academics;
using iucs.readernest.domain.Entities.Admission;
using iucs.readernest.domain.Entities.Billing;
using iucs.readernest.domain.Entities.Payouts;
using iucs.readernest.domain.Entities.Sessions;
using iucs.readernest.domain.Entities.Users;
using iucs.readernest.domain.Enums;
using iucs.readernest.domain.Repository;
using Microsoft.EntityFrameworkCore;

namespace iucs.readernest.application.Services
{
    /// <summary>
    /// Read-only additions requested by the client: the month-end Enrolled Students sheet, a
    /// teacher-wise demo sheet, and the teacher's own full payout breakdown. Nothing here writes
    /// data or is called by any existing flow, so existing reports/payouts behave exactly as before.
    /// </summary>
    public interface IClientReportsService
    {
        Task<IReadOnlyList<EnrolledStudentRowDto>> GetEnrolledStudentsAsync(int year, int month, CancellationToken cancellationToken = default);

        Task<TeacherDemoSheetDto> GetTeacherDemoSheetAsync(int year, int month, CancellationToken cancellationToken = default);

        Task<MyPayoutBreakdownDto> GetMyPayoutBreakdownAsync(Guid teacherUserId, int? year, int? month, CancellationToken cancellationToken = default);
    }

    public class ClientReportsService : IClientReportsService
    {
        private readonly IUnitOfWork _unitOfWork;

        public ClientReportsService(IUnitOfWork unitOfWork)
        {
            _unitOfWork = unitOfWork;
        }

        private static (DateTime FromUtc, DateTime ToUtc, DateTime FirstLocal) MonthRange(int year, int month)
        {
            if (year < 2000 || year > 2100 || month < 1 || month > 12)
            {
                throw new DomainValidationException("Please choose a valid month.");
            }

            var zone = TimeZoneInfo.FindSystemTimeZoneById(DateTimeDisplay.DefaultTimeZoneId);
            var firstLocal = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Unspecified);
            return (TimeZoneInfo.ConvertTimeToUtc(firstLocal, zone), TimeZoneInfo.ConvertTimeToUtc(firstLocal.AddMonths(1), zone), firstLocal);
        }

        // ---------------------------------------------------------------- Enrolled students

        /// <summary>
        /// Every student with a successful payment received in that IST month (client, Dec 2026):
        /// new enrolments, upgrades and existing students alike, whenever their demo was. Each
        /// student is listed once. A payment not yet linked to a child record is still listed,
        /// from the family's account and demo booking, so no paid student is left out.
        /// </summary>
        public async Task<IReadOnlyList<EnrolledStudentRowDto>> GetEnrolledStudentsAsync(
            int year, int month, CancellationToken cancellationToken = default)
        {
            var (fromUtc, toUtc, _) = MonthRange(year, month);

            var invoices = await _unitOfWork.Repository<Invoice>().Query()
                .Where(i => i.Status != InvoiceStatus.Cancelled && i.AmountPaid > 0
                    && (i.Transactions.Any(t => t.Status == TransactionStatus.Success && t.PaidAtUtc >= fromUtc && t.PaidAtUtc < toUtc)
                        // Paid without a gateway/manual transaction row: fall back to the invoice's own date.
                        || (i.Status == InvoiceStatus.Paid && i.PaidAtUtc >= fromUtc && i.PaidAtUtc < toUtc
                            && !i.Transactions.Any(t => t.Status == TransactionStatus.Success && t.PaidAtUtc != null))))
                .Select(i => new { i.Id, i.ChildId, i.ParentProfileId })
                .ToListAsync(cancellationToken);

            // A refund leaves the payment marked successful, so money returned in full is taken
            // out here: such a family did not pay for anything.
            var candidateIds = invoices.Select(i => i.Id).ToList();
            var refunds = (await _unitOfWork.Repository<Refund>().Query()
                .Where(r => r.Status == RefundStatus.Processed && candidateIds.Contains(r.PaymentTransaction.InvoiceId))
                .Select(r => new { r.PaymentTransaction.InvoiceId, r.Amount })
                .ToListAsync(cancellationToken))
                .GroupBy(r => r.InvoiceId)
                .ToDictionary(g => g.Key, g => g.Sum(r => r.Amount));
            if (refunds.Count > 0)
            {
                var paidAmounts = await _unitOfWork.Repository<Invoice>().Query()
                    .Where(i => refunds.Keys.Contains(i.Id))
                    .Select(i => new { i.Id, i.AmountPaid })
                    .ToDictionaryAsync(i => i.Id, i => i.AmountPaid, cancellationToken);
                invoices = invoices.Where(i => !refunds.TryGetValue(i.Id, out var back) || back < paidAmounts[i.Id]).ToList();
            }

            if (invoices.Count == 0)
            {
                return [];
            }

            var invoiceIds = invoices.Select(i => i.Id).ToList();
            var parentIds = invoices.Select(i => i.ParentProfileId).Distinct().ToList();

            var bookings = (await _unitOfWork.Repository<DemoBooking>().Query()
                .Where(b => b.InvoiceId != null && invoiceIds.Contains(b.InvoiceId.Value))
                .Select(b => new { b.Id, InvoiceId = b.InvoiceId!.Value, b.ChildName, b.ChildAge, b.ParentPhone, b.ParentEmail })
                .ToListAsync(cancellationToken))
                .GroupBy(b => b.InvoiceId)
                .ToDictionary(g => g.Key, g => g.First());

            var bookingIds = bookings.Values.Select(b => b.Id).ToList();
            var childByBooking = (await _unitOfWork.Repository<EnrollmentForm>().Query()
                .Where(f => f.ChildId != null && f.DemoBookingId != null && bookingIds.Contains(f.DemoBookingId.Value))
                .Select(f => new { BookingId = f.DemoBookingId!.Value, ChildId = f.ChildId!.Value })
                .ToListAsync(cancellationToken))
                .GroupBy(f => f.BookingId)
                .ToDictionary(g => g.Key, g => g.Select(f => f.ChildId).Distinct().ToList());

            var children = await _unitOfWork.Repository<Child>().Query()
                .Where(c => parentIds.Contains(c.ParentProfileId))
                .Select(c => new { c.Id, c.FirstName, c.LastName, c.DateOfBirth, c.ParentProfileId })
                .ToListAsync(cancellationToken);
            var parents = (await _unitOfWork.Repository<ParentProfile>().Query()
                .Where(p => parentIds.Contains(p.Id))
                .Select(p => new { p.Id, p.User.Email, p.User.Phone, p.Address })
                .ToListAsync(cancellationToken))
                .ToDictionary(p => p.Id);

            var childIds = children.Select(c => c.Id).ToList();
            var forms = (await _unitOfWork.Repository<EnrollmentForm>().Query()
                .Where(f => f.ChildId != null && childIds.Contains(f.ChildId.Value) && f.Status == EnrollmentFormStatus.Approved)
                .OrderByDescending(f => f.CreatedAtUtc)
                .Select(f => new { ChildId = f.ChildId!.Value, f.FormDataJson, BookingPhone = f.DemoBooking != null ? f.DemoBooking.ParentPhone : null, BookingAge = f.DemoBooking != null ? f.DemoBooking.ChildAge : null })
                .ToListAsync(cancellationToken))
                .GroupBy(f => f.ChildId)
                .ToDictionary(g => g.Key, g => g.First());
            // Every form the family filled in: a city or email left off one child's form is often
            // on another (a sibling, or one not yet approved).
            var allForms = await _unitOfWork.Repository<EnrollmentForm>().Query()
                .OrderByDescending(f => f.CreatedAtUtc)
                .Select(f => new { f.ParentProfileId, f.FormDataJson })
                .ToListAsync(cancellationToken);
            var familyForms = allForms.ToLookup(f => f.ParentProfileId, f => f.FormDataJson);
            // The same family often holds a second parent account; its forms carry the same phone.
            var formsByPhone = allForms
                .Select(f => new { Phone = PhoneKey(JsonString(f.FormDataJson, "parentPhone")), f.FormDataJson })
                .Where(f => f.Phone.Length == 10)
                .ToLookup(f => f.Phone, f => f.FormDataJson);

            var endOfMonth = DateOnly.FromDateTime(toUtc.AddDays(-1));
            // A date of birth entered wrongly (e.g. this year) gives an age of 0-1; prefer any
            // other recorded age over printing an implausible one.
            static int? Plausible(int? a) => a is >= 2 and <= 25 ? a : null;

            var rows = new Dictionary<string, EnrolledStudentRowDto>(StringComparer.OrdinalIgnoreCase);
            // Payments that name their child first, so an unlinked second payment from the same
            // family is recognised as already counted.
            // One payment can cover siblings enrolled from the same demo booking: each is listed.
            var linked = invoices.SelectMany(i =>
            {
                var booking = bookings.GetValueOrDefault(i.Id);
                var ids = i.ChildId is { } own ? [own]
                    : booking is not null && childByBooking.TryGetValue(booking.Id, out var enrolled) ? enrolled
                    : [];
                return ids.Count == 0
                    ? [new { Invoice = i, Booking = booking, ChildId = (Guid?)null }]
                    : ids.Select(id => new { Invoice = i, Booking = booking, ChildId = (Guid?)id }).ToArray();
            }).OrderByDescending(x => x.ChildId.HasValue).ToList();
            var countedParents = new HashSet<Guid>();

            foreach (var item in linked)
            {
                var parentId = item.Invoice.ParentProfileId;
                var family = children.Where(c => c.ParentProfileId == parentId).ToList();
                var child = family.FirstOrDefault(c => c.Id == item.ChildId)
                    ?? family.FirstOrDefault(c => string.Equals(c.FirstName, item.Booking?.ChildName.Split(' ')[0], StringComparison.OrdinalIgnoreCase))
                    // Only when nothing names the student: a booking for a new sibling must not be
                    // filed under the child the family already has.
                    ?? (item.Booking is null && family.Count == 1 ? family[0] : null);

                // Nothing says which child, and this family is already on the sheet.
                if (child is null && item.Booking is null && countedParents.Contains(parentId))
                {
                    continue;
                }

                var parent = parents.GetValueOrDefault(parentId);
                var form = child is null ? null : forms.GetValueOrDefault(child.Id);
                var json = form?.FormDataJson;
                int? FromDob(string? text) => DateOnly.TryParse(text, out var d) ? Plausible(AgeOn(d, endOfMonth)) : null;

                var name = child is not null
                    ? $"{child.FirstName} {child.LastName}".Trim()
                    : item.Booking?.ChildName.Trim()
                        ?? string.Join(", ", family.Select(c => $"{c.FirstName} {c.LastName}".Trim()));
                var key = child is not null ? child.Id.ToString() : $"{parentId}|{name}";

                var phone = FirstNonEmpty(parent?.Phone, form?.BookingPhone, item.Booking?.ParentPhone, JsonString(json, "parentPhone"));
                // This account's own forms first, then any other form with the same phone number.
                var related = familyForms[parentId].Concat(formsByPhone[PhoneKey(phone)]).ToList();

                countedParents.Add(parentId);
                rows.TryAdd(key, new EnrolledStudentRowDto
                {
                    Age = (child?.DateOfBirth is { } dob ? Plausible(AgeOn(dob, endOfMonth)) : null)
                        ?? Plausible(form?.BookingAge)
                        ?? Plausible(item.Booking?.ChildAge)
                        ?? FromDob(JsonString(json, "childDateOfBirth"))
                        ?? FromDob(JsonString(json, "dob")),
                    ChildName = name,
                    Email = new[] { parent?.Email, JsonString(json, "parentEmail") }
                        .Concat(related.Select(f => JsonString(f, "parentEmail")))
                        .Append(item.Booking?.ParentEmail)
                        .FirstOrDefault(e => !string.IsNullOrWhiteSpace(e) && ParentLogin.IsDeliverable(e))?.Trim() ?? "",
                    Phone = phone,
                    City = related.Prepend(json)
                        .Select(f => ResolveCity(f, null))
                        .FirstOrDefault(c => c.Length > 0) ?? ResolveCity(null, parent?.Address),
                });
            }

            return MergeDuplicates(rows.Values).OrderBy(r => r.ChildName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// The same child entered twice (two child records, or two parent accounts): same name and
        /// the same phone or email. Listed once, keeping whatever either entry knows.
        /// </summary>
        private static List<EnrolledStudentRowDto> MergeDuplicates(IEnumerable<EnrolledStudentRowDto> rows)
        {
            var merged = new List<EnrolledStudentRowDto>();
            foreach (var row in rows)
            {
                var same = merged.FirstOrDefault(m =>
                    string.Equals(m.ChildName, row.ChildName, StringComparison.OrdinalIgnoreCase)
                    && ((PhoneKey(row.Phone).Length > 0 && PhoneKey(m.Phone) == PhoneKey(row.Phone))
                        || (row.Email.Length > 0 && string.Equals(m.Email, row.Email, StringComparison.OrdinalIgnoreCase))));
                if (same is null)
                {
                    merged.Add(row);
                    continue;
                }

                same.Age ??= row.Age;
                same.Email = FirstNonEmpty(same.Email, row.Email);
                same.Phone = FirstNonEmpty(same.Phone, row.Phone);
                same.City = FirstNonEmpty(same.City, row.City);
            }

            return merged;
        }

        /// <summary>Last ten digits, so "+91 98765 43210" and "9876543210" match.</summary>
        private static string PhoneKey(string? phone)
        {
            var digits = new string((phone ?? "").Where(char.IsDigit).ToArray());
            return digits.Length > 10 ? digits[^10..] : digits;
        }

        private static int AgeOn(DateOnly dob, DateOnly on)
        {
            var age = on.Year - dob.Year;
            if (on < dob.AddYears(age))
            {
                age--;
            }
            return Math.Max(age, 0);
        }

        private static string FirstNonEmpty(params string?[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";

        private static string? JsonString(string? json, string key)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        if (string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                        {
                            return p.Value.GetString();
                        }
                    }
                }
            }
            catch (JsonException)
            {
            }

            return null;
        }

        /// <summary>
        /// The enrollment form has only a free-text home address (street, city, PIN), so the city
        /// is read from an explicit "city" answer when present, else taken from that address:
        /// PIN-code parts are dropped, then the part before the last one (the state) -- or the
        /// last part when the address has only two. Blank when no address was given.
        /// </summary>
        private static string ResolveCity(string? formJson, string? profileAddress)
        {
            var city = JsonString(formJson, "city");
            if (!string.IsNullOrWhiteSpace(city))
            {
                return city.Trim();
            }

            var address = FirstNonEmpty(JsonString(formJson, "address"), profileAddress);
            if (address.Length == 0)
            {
                return "";
            }

            var parts = address.Split(new[] { ',', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => new string(p.Where(ch => !char.IsDigit(ch)).ToArray()).Trim(' ', '-', '.'))
                .Where(p => p.Length > 1)
                .ToList();
            return parts.Count switch
            {
                0 => "",
                1 => parts[0],
                2 => parts[1],
                _ => parts[^2],
            };
        }

        // ---------------------------------------------------------------- Teacher-wise demos

        public async Task<TeacherDemoSheetDto> GetTeacherDemoSheetAsync(
            int year, int month, CancellationToken cancellationToken = default)
        {
            var (fromUtc, toUtc, firstLocal) = MonthRange(year, month);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(DateTimeDisplay.DefaultTimeZoneId);

            // Counted from the sessions themselves (not from bookings), once per session, so demos
            // with no booking, or shared between bookings, are neither lost nor double-counted.
            var sessions = await _unitOfWork.Repository<ClassSession>().Query()
                .Where(s => s.Type == SessionType.Demo
                    && s.ScheduledStartAtUtc >= fromUtc && s.ScheduledStartAtUtc < toUtc)
                .Select(s => new
                {
                    s.Id,
                    s.ScheduledStartAtUtc,
                    s.Status,
                    Teacher = s.TeacherProfile.User.FirstName + " " + s.TeacherProfile.User.LastName,
                })
                .OrderBy(s => s.ScheduledStartAtUtc)
                .ToListAsync(cancellationToken);

            var ids = sessions.Select(s => s.Id).ToList();
            var students = (await _unitOfWork.Repository<DemoBooking>().Query()
                .Where(b => b.ClassSessionId != null && ids.Contains(b.ClassSessionId.Value))
                .Select(b => new { SessionId = b.ClassSessionId!.Value, b.ChildName })
                .ToListAsync(cancellationToken))
                .GroupBy(b => b.SessionId)
                .ToDictionary(g => g.Key, g => string.Join(", ", g.Select(x => x.ChildName).Distinct()));

            var recordedSeconds = (await _unitOfWork.Repository<SessionRecording>().Query()
                .Where(r => ids.Contains(r.ClassSessionId))
                .Select(r => new { r.ClassSessionId, r.DurationSeconds })
                .ToListAsync(cancellationToken))
                .GroupBy(r => r.ClassSessionId)
                .ToDictionary(g => g.Key, g => g.Sum(r => r.DurationSeconds ?? 0));
            var recorded = recordedSeconds.ToDictionary(x => x.Key, x => (int)Math.Round(x.Value / 60.0));
            // Marked teacher no-show, yet 5+ minutes were recorded: the demo was held (the same rule
            // the no-show detector now applies). Counted as conducted here; pay is not touched.
            bool HeldDespiteNoShow(Guid id, SessionStatus st) =>
                st == SessionStatus.TeacherNoShow && recordedSeconds.GetValueOrDefault(id) >= 5 * 60;
            bool Missed(SessionStatus st) => st is SessionStatus.TeacherNoShow or SessionStatus.StudentNoShow or SessionStatus.Cancelled;

            static string Label(SessionStatus s) => s switch
            {
                SessionStatus.Completed => "Conducted",
                SessionStatus.TeacherNoShow => "Teacher no-show",
                SessionStatus.StudentNoShow => "Student no-show",
                SessionStatus.Cancelled => "Cancelled",
                SessionStatus.Rescheduled => "Rescheduled",
                SessionStatus.Scheduled or SessionStatus.CarriedForward => "Scheduled (not held yet)",
                SessionStatus.InProgress => "In progress",
                _ => s.ToString(),
            };

            var details = sessions.Select(s => new TeacherDemoDetailRowDto
            {
                TeacherName = s.Teacher.Trim(),
                DateTimeLabel = TimeZoneInfo.ConvertTimeFromUtc(s.ScheduledStartAtUtc, zone).ToString("dd MMM yyyy, h:mm tt"),
                StudentName = students.TryGetValue(s.Id, out var n) ? n : "—",
                Status = HeldDespiteNoShow(s.Id, s.Status) ? "Conducted (was marked teacher no-show)" : Label(s.Status),
                RecordedMinutes = recorded.TryGetValue(s.Id, out var rm) ? rm : 0,
            }).ToList();

            var summary = sessions.GroupBy(s => s.Teacher.Trim())
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new TeacherDemoSummaryRowDto
                {
                    TeacherName = g.Key,
                    TotalScheduled = g.Count(),
                    Conducted = g.Count(s => s.Status == SessionStatus.Completed || HeldDespiteNoShow(s.Id, s.Status)),
                    TeacherNoShow = g.Count(s => s.Status == SessionStatus.TeacherNoShow && !HeldDespiteNoShow(s.Id, s.Status)),
                    StudentNoShow = g.Count(s => s.Status == SessionStatus.StudentNoShow),
                    CancelledOrRescheduled = g.Count(s => s.Status is SessionStatus.Cancelled or SessionStatus.Rescheduled),
                    Other = g.Count(s => s.Status is SessionStatus.Scheduled or SessionStatus.CarriedForward or SessionStatus.InProgress),
                    MarkedMissedButRecorded = g.Count(s => Missed(s.Status) && recorded.TryGetValue(s.Id, out var rm2) && rm2 > 0),
                })
                .ToList();

            return new TeacherDemoSheetDto { MonthLabel = firstLocal.ToString("MMMM yyyy"), Summary = summary, Details = details };
        }

        // ---------------------------------------------------------------- Teacher payout breakdown

        public async Task<MyPayoutBreakdownDto> GetMyPayoutBreakdownAsync(
            Guid teacherUserId, int? year, int? month, CancellationToken cancellationToken = default)
        {
            var teacher = await _unitOfWork.Repository<TeacherProfile>()
                .FirstOrDefaultAsync(t => t.UserId == teacherUserId, cancellationToken)
                ?? throw new NotFoundException("No teacher profile is linked to the current account.");

            var now = DateTime.UtcNow;
            var y = year ?? now.Year;
            var m = month ?? now.Month;

            // Strictly this teacher's own payout -- the id comes from their profile, never from the caller.
            var payout = await _unitOfWork.Repository<Payout>().Query()
                .Include(p => p.Items).ThenInclude(i => i.ClassSession).ThenInclude(cs => cs!.Batch)
                .FirstOrDefaultAsync(p => p.TeacherProfileId == teacher.Id && p.PeriodYear == y && p.PeriodMonth == m, cancellationToken);

            var unattended = await GetUnattendedClassLinesAsync(teacher.Id, y, m, cancellationToken);

            if (payout is null)
            {
                return new MyPayoutBreakdownDto
                {
                    PeriodYear = y,
                    PeriodMonth = m,
                    TotalSessions = unattended.Count,
                    UnpaidSessions = unattended.Count,
                    Lines = unattended,
                };
            }

            var lines = payout.Items.OrderBy(i => i.ClassSession?.ScheduledStartAtUtc ?? i.CreatedAtUtc).Select(i =>
            {
                var hasClass = i.ClassSessionId != null;
                var (label, kind) = i.Type switch
                {
                    PayoutItemType.SessionEarning => ("Class earning", i.Amount > 0 ? "Earning" : "NotPaid"),
                    PayoutItemType.StudentNoShowWaiting => ("Waiting pay (student no-show)", "Addition"),
                    PayoutItemType.TeacherNoShowDeduction => ("Teacher no-show deduction", "Deduction"),
                    _ => (i.Amount < 0 ? "Deduction" : "Addition", i.Amount < 0 ? "Deduction" : "Addition"),
                };
                var original = i.AmountBeforeReview is { } o && o != i.Amount ? o : (decimal?)null;
                return new MyPayoutLineDto
                {
                    Id = i.Id,
                    Date = i.ClassSession?.ScheduledStartAtUtc ?? (hasClass ? null : i.CreatedAtUtc),
                    ClassName = i.ClassSession?.Batch?.Name ?? (i.ClassSession?.Type == SessionType.Demo ? "Demo class" : hasClass ? "Class session" : ""),
                    Label = label,
                    Kind = kind,
                    Amount = i.Amount,
                    OriginalAmount = original,
                    Reason = i.Note ?? "",
                };
            }).Concat(unattended).OrderBy(l => l.Date).ToList();

            var sessionItems = payout.Items.Where(i => i.ClassSessionId != null && i.Type is
                PayoutItemType.SessionEarning or PayoutItemType.StudentNoShowWaiting or PayoutItemType.TeacherNoShowDeduction).ToList();
            var payable = sessionItems.Where(i => i.Type != PayoutItemType.TeacherNoShowDeduction && i.Amount > 0)
                .Select(i => i.ClassSessionId).Distinct().Count();
            var total = sessionItems.Select(i => i.ClassSessionId).Distinct().Count() + unattended.Count;

            var changes = await _unitOfWork.Repository<PayoutChange>().Query()
                .Where(c => c.PayoutId == payout.Id)
                .OrderByDescending(c => c.CreatedAtUtc)
                .Select(c => new MyPayoutChangeDto
                {
                    Description = c.Description,
                    Reason = c.Reason,
                    AmountBefore = c.AmountBefore,
                    AmountAfter = c.AmountAfter,
                    ChangedAtUtc = c.CreatedAtUtc,
                })
                .ToListAsync(cancellationToken);

            return new MyPayoutBreakdownDto
            {
                PeriodYear = y,
                PeriodMonth = m,
                Status = payout.Status.ToString(),
                TotalSessions = total,
                PayableSessions = payable,
                UnpaidSessions = total - payable,
                ClassEarnings = payout.Items.Where(i => i.Type == PayoutItemType.SessionEarning).Sum(i => i.Amount),
                TotalAdditions = payout.Items.Where(i => i.Type != PayoutItemType.SessionEarning && i.Amount > 0).Sum(i => i.Amount),
                TotalDeductions = payout.Items.Where(i => i.Type != PayoutItemType.SessionEarning && i.Amount < 0).Sum(i => -i.Amount),
                FinalAmount = payout.TotalAmount,
                Lines = lines,
                Changes = changes,
            };
        }

        /// <summary>
        /// Batch classes the family neither joined nor cancelled: they count as Completed and earn
        /// no payout line at all, so without these rows the teacher would see the class vanish with
        /// no reason. Display only -- zero amount, nothing is written.
        /// </summary>
        private async Task<List<MyPayoutLineDto>> GetUnattendedClassLinesAsync(
            Guid teacherProfileId, int year, int month, CancellationToken cancellationToken)
        {
            var (fromUtc, toUtc, _) = MonthRange(year, month);

            var sessions = await _unitOfWork.Repository<ClassSession>().Query()
                .Where(s => s.TeacherProfileId == teacherProfileId
                    && s.BatchId != null
                    // Cancelled too: staff may have corrected it, and it must not vanish again.
                    && (s.Status == SessionStatus.Completed || s.Status == SessionStatus.Cancelled)
                    && s.ScheduledStartAtUtc >= fromUtc && s.ScheduledStartAtUtc < toUtc
                    && _unitOfWork.Repository<ClassSessionEventLog>().Query()
                        .Any(e => e.ClassSessionId == s.Id && e.EventType == ClassSessionEventType.StudentNoShow)
                    && !_unitOfWork.Repository<PayoutItem>().Query().Any(i => i.ClassSessionId == s.Id))
                .Select(s => new { s.Id, s.ScheduledStartAtUtc, s.Status, BatchName = s.Batch!.Name })
                .ToListAsync(cancellationToken);

            return sessions.OrderBy(s => s.ScheduledStartAtUtc).Select(s => new MyPayoutLineDto
            {
                Id = s.Id,
                Date = s.ScheduledStartAtUtc,
                ClassName = s.BatchName,
                Label = s.Status == SessionStatus.Cancelled ? "Not paid (class cancelled)" : "Not paid (student did not join)",
                Kind = "NotPaid",
                Amount = 0m,
                Reason = s.Status == SessionStatus.Cancelled
                    ? "The family did not join. The class was later changed to Cancelled by staff, so there is no pay for it."
                    : "The family did not join and did not cancel before the cut-off. The class counts as completed, with no make-up class and no pay.",
            }).ToList();
        }
    }
}
