using Oadm.Contracts.Devices;

namespace Oadm.Client.Tests;

/// <summary>The one rule "too weak for AXIS OS 13": neither 15 characters nor 12 with all four kinds.</summary>
public sealed class AxisOs13PasswordTests
{
    [Theory]
    [InlineData("abcdefghijklmn", true)] // 14, one kind
    [InlineData("abcdefghijklmno", false)] // 15
    [InlineData("Abcdefgh1!x", true)] // 11, all four
    [InlineData("Abcdefgh1!xy", false)] // 12, all four
    [InlineData("Abcdefgh1!xyzw", false)] // 14, all four
    [InlineData("abcdefgh1!xy", true)] // 12, no capital
    [InlineData("ABCDEFGH1!XY", true)] // 12, no small letter
    [InlineData("Abcdefghi!xy", true)] // 12, no number
    [InlineData("Abcdefgh12xy", true)] // 12, no special character
    [InlineData("", true)]
    public void Passwords_that_meet_neither_profile_are_too_weak(string password, bool expected) =>
        Assert.Equal(expected, PasswordRules.IsTooWeakForAxisOs13(password));
}
