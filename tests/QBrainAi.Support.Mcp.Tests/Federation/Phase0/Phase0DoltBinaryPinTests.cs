using System.Runtime.InteropServices;
using Xunit.Sdk;

namespace QBrainAi.Support.Mcp.Tests.Federation.Phase0;

/// <summary>Proves the exact Dolt binary check accepts only the pinned checksum for the matching x64 platform.</summary>
/// <remarks>
/// 2026-11-24, TASK-FEDPH0-005 B5; FR-MCP-185 ac-LocalAppUserCannotPush;
/// TR-MCP-FEDERATION-012; TEST-MCP-233.
/// The independent expected values are from Windows r29 and the checksum-verified LAB Dolt 2.7.4 release.
/// </remarks>
public sealed class Phase0DoltBinaryPinTests
{
    private const string WindowsPin = "6738042061E4802F2AFCBE35A79B0591FB94891FB1B3E22BFF25B8C58ABE016A";
    private const string LinuxPin = "EFD76F2FC49872949BE32DC925D695E6A73BCD0402BEC874A8BBF90912A3A9D4";
    private const string ChangedPin = "7738042061E4802F2AFCBE35A79B0591FB94891FB1B3E22BFF25B8C58ABE016A";

    /// <summary>Exercises acceptance and expected rejection through the same assertion boundary.</summary>
    /// <param name="windows">Whether the fixture presents Windows.</param>
    /// <param name="linux">Whether the fixture presents Linux.</param>
    /// <param name="architecture">Architecture supplied to the fixture.</param>
    /// <param name="observed">Checksum observed by the fixture.</param>
    /// <param name="expected">Independent expected checksum, or null for unsupported platform input.</param>
    /// <param name="accept">Whether the supplied observation should pass.</param>
    [Theory]
    [InlineData(true, false, Architecture.X64, WindowsPin, WindowsPin, true)]
    [InlineData(false, true, Architecture.X64, LinuxPin, LinuxPin, true)]
    [InlineData(true, false, Architecture.X64, LinuxPin, WindowsPin, false)]
    [InlineData(false, true, Architecture.X64, WindowsPin, LinuxPin, false)]
    [InlineData(true, false, Architecture.X64, ChangedPin, WindowsPin, false)]
    [InlineData(false, false, Architecture.X64, LinuxPin, null, false)]
    [InlineData(false, true, Architecture.Arm64, LinuxPin, null, false)]
    [InlineData(true, true, Architecture.X64, WindowsPin, null, false)]
    public void RejectsUnpinnedOrUnsupportedExecutable(
        bool windows, bool linux, Architecture architecture, string observed, string? expected, bool accept)
    {
        VerifyOutcome(() => Phase0DoltBinaryPin.AssertMatch(windows, linux, architecture, observed), expected, accept);
    }

    /// <summary>Checks acceptance or the exact expected rejection category.</summary>
    private static void VerifyOutcome(Action verify, string? expected, bool accept)
    {
        if (accept)
            verify();
        else if (expected is null)
            Assert.Throws<PlatformNotSupportedException>(verify);
        else
            Assert.ThrowsAny<XunitException>(verify);
    }
}
