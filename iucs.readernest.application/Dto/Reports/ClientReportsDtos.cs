namespace iucs.readernest.application.Dto.Reports
{
    /// <summary>One paid, enrolled child on the month-end "Enrolled Students" sheet.</summary>
    public class EnrolledStudentRowDto
    {
        public int? Age { get; set; }
        public string ChildName { get; set; } = null!;
        /// <summary>The family's contact email (children have no login of their own); blank when the family has none.</summary>
        public string Email { get; set; } = "";
        public string Phone { get; set; } = "";
        public string City { get; set; } = "";
    }

    /// <summary>Teacher-wise demo sheet: one summary row per teacher.</summary>
    public class TeacherDemoSummaryRowDto
    {
        public string TeacherName { get; set; } = null!;
        public int TotalScheduled { get; set; }
        /// <summary>Demos that were actually held (session status Completed).</summary>
        public int Conducted { get; set; }
        public int TeacherNoShow { get; set; }
        public int StudentNoShow { get; set; }
        public int CancelledOrRescheduled { get; set; }
        public int Other { get; set; }
        /// <summary>Demos marked no-show / cancelled that nevertheless have a class recording -- likely held.</summary>
        public int MarkedMissedButRecorded { get; set; }
    }

    /// <summary>Teacher-wise demo sheet: one detail row per demo session.</summary>
    public class TeacherDemoDetailRowDto
    {
        public string TeacherName { get; set; } = null!;
        public string DateTimeLabel { get; set; } = null!;
        public string StudentName { get; set; } = "—";
        public string Status { get; set; } = null!;
        /// <summary>Total recorded minutes for the demo (0 = no recording).</summary>
        public int RecordedMinutes { get; set; }
    }

    public class TeacherDemoSheetDto
    {
        public string MonthLabel { get; set; } = null!;
        public IReadOnlyList<TeacherDemoSummaryRowDto> Summary { get; set; } = [];
        public IReadOnlyList<TeacherDemoDetailRowDto> Details { get; set; } = [];
    }

    /// <summary>One line of the teacher's own payout statement, with the exact reason.</summary>
    public class MyPayoutLineDto
    {
        public Guid Id { get; set; }
        public DateTime? Date { get; set; }
        public string ClassName { get; set; } = "";
        /// <summary>"Class earning", "Addition", "Deduction", "Waiting pay (student no-show)", "Teacher no-show deduction".</summary>
        public string Label { get; set; } = "";
        /// <summary>Addition | Deduction | Earning | NotPaid</summary>
        public string Kind { get; set; } = "Earning";
        public decimal Amount { get; set; }
        /// <summary>The amount before an approval decision / correction changed it; null when unchanged.</summary>
        public decimal? OriginalAmount { get; set; }
        public string Reason { get; set; } = "";
    }

    public class MyPayoutChangeDto
    {
        public string Description { get; set; } = "";
        public string Reason { get; set; } = "";
        public decimal AmountBefore { get; set; }
        public decimal AmountAfter { get; set; }
        public DateTime ChangedAtUtc { get; set; }
    }

    /// <summary>Everything Admin/HR see for a teacher's month, in a teacher-safe shape.</summary>
    public class MyPayoutBreakdownDto
    {
        public int PeriodYear { get; set; }
        public int PeriodMonth { get; set; }
        public string? Status { get; set; }
        /// <summary>Every class on the statement: earned, waiting-paid, or lost to a teacher no-show.</summary>
        public int TotalSessions { get; set; }
        /// <summary>Classes that actually pay (amount above zero).</summary>
        public int PayableSessions { get; set; }
        public int UnpaidSessions { get; set; }
        public decimal ClassEarnings { get; set; }
        public decimal TotalAdditions { get; set; }
        public decimal TotalDeductions { get; set; }
        public decimal FinalAmount { get; set; }
        public IReadOnlyList<MyPayoutLineDto> Lines { get; set; } = [];
        public IReadOnlyList<MyPayoutChangeDto> Changes { get; set; } = [];
    }
}
