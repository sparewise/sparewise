using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class MachineProfileTests
{
    [Theory]
    [InlineData(false, false, false, DesktopKind.Local)]
    [InlineData(true, false, false, DesktopKind.RemoteDesktop)]
    [InlineData(true, true, false, DesktopKind.Citrix)]
    [InlineData(true, false, true, DesktopKind.AzureVirtualDesktop)]
    public void The_desktop_kind_comes_from_what_Windows_records(bool remote, bool citrix, bool avd, DesktopKind expected) =>
        Assert.Equal(expected, MachineProfile.DesktopFrom(remote, citrix, avd));

    [Fact]
    public void School_laptops_are_recognised_by_edition_drive_and_memory()
    {
        var p = new MachineProfile(DesktopKind.Local, false, false, "CloudEdition", "Arm64", 4L << 30,
            [new DriveProfile(@"C:\", "NTFS", 64L * 1000 * 1000 * 1000), new DriveProfile(@"D:\", "ReFS", 500L * 1000 * 1000 * 1000)]);
        Assert.True(p.WindowsSe);
        Assert.True(p.LowMemory);
        Assert.True(p.Drives[0].Small);
        Assert.False(p.Drives[1].Small);
        Assert.True(p.Drives[1].ReFs);
        Assert.False(p.Virtual);
    }

    [Fact]
    public void An_ordinary_pc_is_not_called_small_or_school()
    {
        var p = new MachineProfile(DesktopKind.Local, false, false, "Professional", "X64", 16L << 30,
            [new DriveProfile(@"C:\", "NTFS", 1000L * 1000 * 1000 * 1000)]);
        Assert.False(p.WindowsSe);
        Assert.False(p.LowMemory);
        Assert.False(p.Drives[0].Small);
    }

    [Theory]
    [InlineData("Micro-Star International Co., Ltd.", "Summit E14FlipEvo A13MT", null)]
    [InlineData("VMware, Inc.", "VMware20,1", "VMware")]
    [InlineData("innotek GmbH", "VirtualBox", "VirtualBox")]
    [InlineData("Parallels International GmbH.", "Parallels ARM Virtual Machine", "Parallels")]
    [InlineData("Microsoft Corporation", "Virtual Machine", "Hyper-V")]
    [InlineData("Microsoft Corporation", "Surface Laptop 7", null)]
    [InlineData("QEMU", "Standard PC (Q35 + ICH9, 2009)", "QEMU/KVM")]
    public void A_virtual_machine_is_named_from_the_firmware(string maker, string product, string? expected) =>
        Assert.Equal(expected, MachineProfile.VirtualMachineFrom(maker, product));
}
