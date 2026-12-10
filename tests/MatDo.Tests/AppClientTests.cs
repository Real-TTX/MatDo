using MatDo.Data;
using MatDo.Services.Apps;

namespace MatDo.Tests;

public sealed class AppClientTests
{
    [Fact]
    public void The_iPhone_app_is_MatDo_also_under_its_old_name()
    {
        Assert.True(AppDeviceService.IsIos("matdo-ios"));
        Assert.True(AppDeviceService.IsIos("thixdo-ios"));
        Assert.False(AppDeviceService.IsIos("thixdo"));
        Assert.Equal(AppDeviceService.ClientName("matdo-ios"), AppDeviceService.ClientName("thixdo-ios"));
        Assert.Equal(TaskSource.Mobile, AppEditService.SourceOf("thixdo-ios"));
        Assert.Equal(TaskSource.Mobile, AppEditService.SourceOf("matdo-ios"));
        Assert.Equal(TaskSource.App, AppEditService.SourceOf("thixdo"));
    }
}
