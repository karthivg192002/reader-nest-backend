using iucs.readernest.api.Services;
using Xunit;
using static iucs.readernest.api.Services.NoShowDetectionBackgroundService;

namespace iucs.readernest.tests;

public class NoShowDemoRecordingTests
{
    private static readonly DateTime End = new(2026, 11, 14, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Recorded_demo_is_completed_not_marked_no_show()
    {
        Assert.Equal(AbsentTeacherDemoOutcome.CompleteAsHeld,
            DecideAbsentTeacherDemo(End.AddMinutes(40), End, recordedSeconds: 16 * 60));
    }

    [Fact]
    public void Demo_without_recording_waits_for_it_to_arrive_then_is_marked_no_show_as_before()
    {
        Assert.Equal(AbsentTeacherDemoOutcome.Wait, DecideAbsentTeacherDemo(End.AddMinutes(-10), End, 0));
        Assert.Equal(AbsentTeacherDemoOutcome.Wait, DecideAbsentTeacherDemo(End.AddMinutes(29), End, 0));
        Assert.Equal(AbsentTeacherDemoOutcome.MarkNoShow, DecideAbsentTeacherDemo(End.AddMinutes(31), End, 0));
    }

    [Fact]
    public void A_few_seconds_of_test_recording_does_not_count_as_a_held_demo()
    {
        Assert.Equal(AbsentTeacherDemoOutcome.MarkNoShow, DecideAbsentTeacherDemo(End.AddHours(2), End, 40));
    }

    [Fact]
    public void A_recording_is_enough_even_before_the_settle_window_ends()
    {
        Assert.Equal(AbsentTeacherDemoOutcome.CompleteAsHeld, DecideAbsentTeacherDemo(End.AddMinutes(5), End, 600));
    }
}
