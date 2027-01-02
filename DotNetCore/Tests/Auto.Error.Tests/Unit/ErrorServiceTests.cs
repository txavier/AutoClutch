using AutoClutch.AutoError;

namespace AutoClutch.AutoError.Tests.Unit;

public class ErrorServiceTests
{
    [Fact]
    public void NewService_HasNoErrors()
    {
        var service = new ErrorService();

        Assert.False(service.HasErrors);
        Assert.Empty(service.GetErrorList());
    }

    [Fact]
    public void AddError_RecordsMessage()
    {
        var service = new ErrorService();

        service.AddError("Something failed.");

        Assert.True(service.HasErrors);
        Assert.Equal(new[] { "Something failed." }, service.GetErrorList());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void AddError_BlankMessage_IsIgnored(string? message)
    {
        var service = new ErrorService();

        service.AddError(message!);

        Assert.False(service.HasErrors);
    }

    [Fact]
    public void AddErrors_RecordsEachMessage()
    {
        var service = new ErrorService();

        service.AddErrors(["first", "", "second"]);

        Assert.Equal(new[] { "first", "second" }, service.GetErrorList());
    }

    [Fact]
    public void AddErrors_NullSequence_IsIgnored()
    {
        var service = new ErrorService();

        service.AddErrors(null!);

        Assert.False(service.HasErrors);
    }

    [Fact]
    public void GetErrorList_ReturnsSnapshotUnaffectedByLaterErrors()
    {
        var service = new ErrorService();
        service.AddError("first");

        var snapshot = service.GetErrorList().ToList();
        service.AddError("second");

        Assert.Equal(new[] { "first" }, snapshot);
        Assert.Equal(new[] { "first", "second" }, service.GetErrorList());
    }

    [Fact]
    public void GetAggregateErrorMessage_JoinsDistinctMessagesWithSpaces()
    {
        var service = new ErrorService();
        service.AddErrors(["first", "second", "first"]);

        Assert.Equal("first second", service.GetAggregateErrorMessage());
    }

    [Fact]
    public void GetAggregateErrorMessage_NoErrors_ReturnsPlaceholder()
    {
        var service = new ErrorService();

        Assert.Equal("No specific error information available.", service.GetAggregateErrorMessage());
    }

    [Fact]
    public void StaticGetAggregateErrorMessage_NullOrEmpty_ReturnsPlaceholder()
    {
        Assert.Equal("No specific error information available.", ErrorService.GetAggregateErrorMessage(null!));
        Assert.Equal("No specific error information available.", ErrorService.GetAggregateErrorMessage([]));
        Assert.Equal("No specific error information available.", ErrorService.GetAggregateErrorMessage(["", " "]));
    }

    [Fact]
    public void Clear_RemovesEveryError()
    {
        var service = new ErrorService();
        service.AddErrors(["first", "second"]);

        service.Clear();

        Assert.False(service.HasErrors);
        Assert.Empty(service.GetErrorList());
        Assert.Equal("No specific error information available.", service.GetAggregateErrorMessage());
    }

    [Fact]
    public void InterfaceExposesSameBehavior()
    {
        IErrorService service = new ErrorService();

        service.AddError("problem");

        Assert.True(service.HasErrors);
        Assert.Equal("problem", service.GetAggregateErrorMessage());
    }
}
