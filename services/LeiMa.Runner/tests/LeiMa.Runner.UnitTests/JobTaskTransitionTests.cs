using System.Reflection;
using System.Text.Json;
using LeiMa.Common;
using LeiMa.Runner.Domain;

namespace LeiMa.Runner.UnitTests;

/// <summary>Tests the moves of a <see cref="JobTask"/> while it is executed: start, execution id, success and failure.</summary>
public class JobTaskTransitionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 9, 30, 0, TimeSpan.Zero);

    private static readonly JobTaskStatus[] AllStatuses = Enum.GetValues<JobTaskStatus>();

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    /// <summary>Builds the second task of a job and puts it in the given status; nothing moves a task to <c>Cancelled</c> yet, so the test sets it directly.</summary>
    private static JobTask TaskWith(JobTaskStatus status)
    {
        var definitions = new[] { new TaskDefinition("a", Json("{}")), new TaskDefinition("b", Json("{}")) };
        var task = Job.Create("Sync", null, definitions).Value.Tasks[1];
        typeof(JobTask).GetProperty(nameof(JobTask.Status))!.SetValue(task, status, BindingFlags.NonPublic | BindingFlags.Instance, null, null, null);
        return task;
    }

    private static JobTask RunningTask()
    {
        var task = TaskWith(JobTaskStatus.Pending);
        Assert.True(task.Start(Now).IsSuccess);
        return task;
    }

    private static void AssertInvalidState(Result result, string expectedMessage)
    {
        Assert.True(result.IsFailure);
        Assert.Equal(JobTask.InvalidStateCode, result.Error.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Equal(expectedMessage, result.Error.Message);
    }

    public static TheoryData<JobTaskStatus> StatusesExcept(params JobTaskStatus[] allowed)
    {
        var data = new TheoryData<JobTaskStatus>();
        foreach (var status in AllStatuses.Except(allowed))
        {
            data.Add(status);
        }

        return data;
    }

    public static TheoryData<JobTaskStatus> NotPending => StatusesExcept(JobTaskStatus.Pending);

    public static TheoryData<JobTaskStatus> NotRunning => StatusesExcept(JobTaskStatus.Running);

    public static TheoryData<JobTaskStatus> NotPendingOrRunning => StatusesExcept(JobTaskStatus.Pending, JobTaskStatus.Running);

    [Fact]
    public void Start_PendingTask_IsRunningAndRecordsTheStartTime()
    {
        var task = TaskWith(JobTaskStatus.Pending);

        var result = task.Start(Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(JobTaskStatus.Running, task.Status);
        Assert.Equal(Now, task.StartedAt);
        Assert.Null(task.FinishedAt);
    }

    [Theory]
    [MemberData(nameof(NotPending))]
    public void Start_TaskThatIsNotPending_IsRefusedAndUnchanged(JobTaskStatus status)
    {
        var task = TaskWith(status);

        var result = task.Start(Now);

        AssertInvalidState(result, $"Task 2 is {status} and cannot be started: only a pending task can be started.");
        Assert.Equal(status, task.Status);
        Assert.Null(task.StartedAt);
    }

    [Fact]
    public void SetExecutionId_RunningTask_StoresItAsSent()
    {
        var task = RunningTask();

        var result = task.SetExecutionId("Exec-42/a");

        Assert.True(result.IsSuccess);
        Assert.Equal("Exec-42/a", task.ExecutionId);
    }

    [Fact]
    public void SetExecutionId_TheSameIdAgain_SucceedsSoARepeatedSaveIsSafe()
    {
        var task = RunningTask();
        task.SetExecutionId("e-1");

        Assert.True(task.SetExecutionId("e-1").IsSuccess);
        Assert.Equal("e-1", task.ExecutionId);
    }

    [Fact]
    public void SetExecutionId_AnotherIdForAnExecutionThatIsAlreadyStored_IsRefusedAndKeepsTheFirst()
    {
        var task = RunningTask();
        task.SetExecutionId("e-1");

        var result = task.SetExecutionId("e-2");

        AssertInvalidState(result, "Task 2 is Running and cannot be given another execution id: it already has an execution.");
        Assert.Equal("e-1", task.ExecutionId);
    }

    [Theory]
    [MemberData(nameof(NotRunning))]
    public void SetExecutionId_TaskThatIsNotRunning_IsRefused(JobTaskStatus status)
    {
        var task = TaskWith(status);

        var result = task.SetExecutionId("e-1");

        AssertInvalidState(result, $"Task 2 is {status} and cannot be given an execution id: only a running task has an execution.");
        Assert.Null(task.ExecutionId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void SetExecutionId_BlankId_IsRefused(string executionId)
    {
        var result = RunningTask().SetExecutionId(executionId);

        Assert.Equal(JobTask.ExecutionIdInvalidCode, result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Equal($"Task 2: the execution id must have 1 to {JobTask.ExecutionIdMaxLength} characters.", result.Error.Message);
    }

    [Fact]
    public void SetExecutionId_IdAtAndOverTheMaximumLength_IsAcceptedAndRefused()
    {
        var task = RunningTask();

        Assert.Equal(JobTask.ExecutionIdInvalidCode, task.SetExecutionId(new string('x', JobTask.ExecutionIdMaxLength + 1)).Error.Code);
        Assert.Null(task.ExecutionId);
        Assert.True(task.SetExecutionId(new string('x', JobTask.ExecutionIdMaxLength)).IsSuccess);
    }

    [Fact]
    public void SetExecutionId_NullId_IsRefused()
    {
        var result = RunningTask().SetExecutionId(null!);

        Assert.Equal(JobTask.ExecutionIdInvalidCode, result.Error.Code);
    }

    [Fact]
    public void Succeed_RunningTask_StoresTheOutputAndFinishes()
    {
        var task = RunningTask();

        var result = task.Succeed(Json("""{"items":[{"id":"c-1"}],"total":1}"""), 1000, Now.AddMinutes(2));

        Assert.True(result.IsSuccess);
        Assert.Equal(JobTaskStatus.Succeeded, task.Status);
        Assert.Equal(Now.AddMinutes(2), task.FinishedAt);
        Assert.Equal("c-1", task.Output!.Value.GetProperty("items")[0].GetProperty("id").GetString());
        Assert.Null(task.ErrorCode);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("\"text\"")]
    [InlineData("[1,2]")]
    [InlineData("{}")]
    public void Succeed_AnyKindOfJsonValue_IsStored(string output)
    {
        var task = RunningTask();

        task.Succeed(Json(output), 1000, Now);

        Assert.Equal(JobTaskStatus.Succeeded, task.Status);
        Assert.NotNull(task.Output);
        Assert.Equal(output, task.Output!.Value.GetRawText());
    }

    [Fact]
    public void Succeed_OutputFromADocumentThatIsDisposedLater_IsStillReadable()
    {
        var task = RunningTask();
        using (var document = JsonDocument.Parse("""{"id":"c-1"}"""))
        {
            task.Succeed(document.RootElement, 1000, Now);
        }

        Assert.Equal("c-1", task.Output!.Value.GetProperty("id").GetString());
    }

    [Fact]
    public void Succeed_OutputAtTheLimit_IsStored()
    {
        var output = Json("""{"a":"bb"}""");
        var size = System.Text.Encoding.UTF8.GetByteCount(output.GetRawText());
        var task = RunningTask();

        var result = task.Succeed(output, size, Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(JobTaskStatus.Succeeded, task.Status);
    }

    [Fact]
    public void Succeed_OutputOneByteOverTheLimit_FailsTheTaskInsteadOfLeavingItRunning()
    {
        var output = Json("""{"a":"bb"}""");
        var size = System.Text.Encoding.UTF8.GetByteCount(output.GetRawText());
        var task = RunningTask();

        var result = task.Succeed(output, size - 1, Now.AddMinutes(1));

        Assert.Equal(JobTask.OutputTooLargeCode, result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Equal($"Task 2: the output is larger than {size - 1} bytes.", result.Error.Message);
        Assert.Equal(JobTaskStatus.Failed, task.Status);
        Assert.Equal(TaskFailureCodes.OutputTooLarge, task.ErrorCode);
        Assert.Equal($"The output is larger than {size - 1} bytes.", task.ErrorMessage);
        Assert.Equal(Now.AddMinutes(1), task.FinishedAt);
        Assert.Null(task.Output);
    }

    [Fact]
    public void Succeed_TheLimitCountsBytesNotCharacters()
    {
        var output = Json("\"éé\"");

        var tooLarge = RunningTask();
        Assert.True(tooLarge.Succeed(output, 4, Now).IsFailure);
        Assert.Equal(JobTaskStatus.Failed, tooLarge.Status);

        var fits = RunningTask();
        Assert.True(fits.Succeed(output, 6, Now).IsSuccess);
        Assert.Equal(JobTaskStatus.Succeeded, fits.Status);
    }

    [Theory]
    [MemberData(nameof(NotRunning))]
    public void Succeed_TaskThatIsNotRunning_IsRefused(JobTaskStatus status)
    {
        var task = TaskWith(status);

        var result = task.Succeed(Json("{}"), 1000, Now);

        AssertInvalidState(result, $"Task 2 is {status} and cannot be succeeded: only a running task can succeed.");
        Assert.Null(task.Output);
    }

    [Fact]
    public void Succeed_NoOutputValueOrALimitBelowOne_Throws()
    {
        var task = RunningTask();

        Assert.Throws<ArgumentException>(() => task.Succeed(default, 1000, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => task.Succeed(Json("{}"), 0, Now));
    }

    [Fact]
    public void Fail_RunningTask_StoresTheCodeAndMessageAndFinishes()
    {
        var task = RunningTask();

        var result = task.Fail("provider.rejected", "The customer does not exist.", Now.AddMinutes(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(JobTaskStatus.Failed, task.Status);
        Assert.Equal("provider.rejected", task.ErrorCode);
        Assert.Equal("The customer does not exist.", task.ErrorMessage);
        Assert.Equal(Now.AddMinutes(1), task.FinishedAt);
        Assert.Null(task.Output);
    }

    [Fact]
    public void Fail_PendingTask_FailsAndTakesTheFailureTimeAsItsStartTimeSoAFinishedTaskAlwaysHasBoth()
    {
        var task = TaskWith(JobTaskStatus.Pending);

        var result = task.Fail(TaskFailureCodes.ParameterResolutionFailed, null, Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(JobTaskStatus.Failed, task.Status);
        Assert.Equal(Now, task.StartedAt);
        Assert.Null(task.ErrorMessage);
        Assert.Equal(Now, task.FinishedAt);
    }

    [Fact]
    public void Fail_RunningTask_KeepsTheTimeItStarted()
    {
        var task = RunningTask();

        task.Fail("provider.rejected", "no", Now.AddMinutes(5));

        Assert.Equal(Now, task.StartedAt);
        Assert.Equal(Now.AddMinutes(5), task.FinishedAt);
    }

    [Fact]
    public void Fail_TheCodesTheRunnerGives_AreTheNamesFromTheExecutionModel()
    {
        Assert.Equal("TimedOut", TaskFailureCodes.TimedOut);
        Assert.Equal("ExecutionNotFound", TaskFailureCodes.ExecutionNotFound);
        Assert.Equal("ParameterResolutionFailed", TaskFailureCodes.ParameterResolutionFailed);
        Assert.Equal("OutputTooLarge", TaskFailureCodes.OutputTooLarge);
        Assert.Equal("Unknown", TaskFailureCodes.Unknown);
    }

    [Fact]
    public void Fail_LongCodeAndMessage_AreCut()
    {
        var task = RunningTask();

        task.Fail(new string('c', 500), new string('m', 5000), Now);

        Assert.Equal(new string('c', JobTask.ErrorCodeMaxLength), task.ErrorCode);
        Assert.Equal(JobTask.ErrorMessageMaxLength + 3, task.ErrorMessage!.Length);
        Assert.EndsWith("...", task.ErrorMessage);
    }

    [Fact]
    public void Fail_CodeAndMessageAtTheMaximum_AreKeptWhole()
    {
        var task = RunningTask();

        task.Fail(new string('c', JobTask.ErrorCodeMaxLength), new string('m', JobTask.ErrorMessageMaxLength), Now);

        Assert.Equal(JobTask.ErrorCodeMaxLength, task.ErrorCode!.Length);
        Assert.Equal(new string('m', JobTask.ErrorMessageMaxLength), task.ErrorMessage);
    }

    [Fact]
    public void Fail_CodeWithSurroundingSpaces_IsTrimmed()
    {
        var task = RunningTask();

        task.Fail("  TimedOut ", "late", Now);

        Assert.Equal("TimedOut", task.ErrorCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public void Fail_BlankCode_StillFailsTheTaskWithTheUnknownCode(string? code)
    {
        var task = RunningTask();

        var result = task.Fail(code, "The provider sent no code.", Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(JobTaskStatus.Failed, task.Status);
        Assert.Equal(TaskFailureCodes.Unknown, task.ErrorCode);
        Assert.Equal("The provider sent no code.", task.ErrorMessage);
        Assert.Equal(Now, task.FinishedAt);
    }

    [Theory]
    [MemberData(nameof(NotPendingOrRunning))]
    public void Fail_TaskThatIsAlreadyFinished_IsRefusedAndKeepsItsResult(JobTaskStatus status)
    {
        var task = TaskWith(status);

        var result = task.Fail("late", "too late", Now);

        AssertInvalidState(result, $"Task 2 is {status} and cannot be failed: only a pending or running task can fail.");
        Assert.Equal(status, task.Status);
        Assert.Null(task.ErrorCode);
    }

    [Fact]
    public void WholeRun_StartExecutionIdSucceed_LeavesTheTaskReadyForTheNext()
    {
        var task = TaskWith(JobTaskStatus.Pending);

        Assert.True(task.Start(Now).IsSuccess);
        Assert.True(task.SetExecutionId("e-1").IsSuccess);
        Assert.True(task.Succeed(Json("""{"id":"c-1"}"""), JobTask.DefaultMaxOutputBytes, Now.AddSeconds(30)).IsSuccess);

        Assert.Equal(JobTaskStatus.Succeeded, task.Status);
        Assert.Equal("e-1", task.ExecutionId);
        Assert.Equal(1, task.Run);
        Assert.Equal(TimeSpan.FromSeconds(30), task.FinishedAt - task.StartedAt);
    }
}
