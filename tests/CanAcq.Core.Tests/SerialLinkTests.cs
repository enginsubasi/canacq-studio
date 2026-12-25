using CanAcq.Core.Device;

namespace CanAcq.Core.Tests;

public sealed class SerialLinkTests
{
    [Fact]
    public void Missing_port_is_reported_as_a_failed_connection()
    {
        using var link = new SerialLink(OperatingSystem.IsWindows() ? "COM250" : "/dev/ttyNONE250");
        Assert.ThrowsAny<IOException>(link.Open);
        Assert.Equal(0, link.BufferLevel);
        Assert.Equal(0, link.Overruns);
    }

    [Fact]
    public void Something_that_is_not_a_serial_port_is_refused()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var link = new SerialLink("NUL");
        var error = Assert.Throws<IOException>(link.Open);
        Assert.Contains("NUL cannot be configured", error.Message);
    }

    [Fact]
    public void Link_that_is_not_open_refuses_data_and_can_be_closed_twice()
    {
        var link = new SerialLink("COM250");
        Assert.Throws<InvalidOperationException>(() => link.Read(new byte[16]));
        Assert.Throws<InvalidOperationException>(() => link.Write([1, 2, 3]));
        link.Dispose();
        link.Dispose();
        Assert.Equal(0, link.BufferLevel);
    }
}
