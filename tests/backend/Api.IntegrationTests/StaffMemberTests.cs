using TravelBooking.Modules.Access.Domain;

namespace TravelBooking.Api.IntegrationTests;

/// <summary>BO-1: the staff directory's rules on the staff member itself (no database): the sign-in profile and the Amadeus sign.</summary>
public sealed class StaffMemberTests
{
    private static readonly DateTimeOffset _at = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void UpdateProfile_ignores_an_invalid_email_and_clips_a_long_name()
    {
        var member = StaffMember.For("issuer", "object", _at);

        member.UpdateProfile(new StaffProfile("  Ada\u0007 " + new string('x', 300), "not-an-email"), _at).ShouldBeTrue();

        member.DisplayName!.Length.ShouldBe(StaffMember.MaxDisplayNameLength);
        member.DisplayName.ShouldStartWith("Ada ");
        member.DisplayName.ShouldNotContain("\u0007");
        member.Email.ShouldBeNull();
        member.ProfileUpdatedAt.ShouldBe(_at);

        member.UpdateProfile(new StaffProfile(null, "a@b@c.test"), _at.AddMinutes(1)).ShouldBeFalse(); // two '@': ignored
        member.UpdateProfile(new StaffProfile(null, " Ada.Lovelace@Staff.Test "), _at.AddMinutes(2)).ShouldBeTrue();
        member.Email.ShouldBe("ada.lovelace@staff.test");
    }

    [Fact]
    public void UpdateProfile_without_change_returns_false()
    {
        var member = StaffMember.For("issuer", "object", _at);
        member.UpdateProfile(new StaffProfile("Ada", "ada@staff.test"), _at).ShouldBeTrue();

        member.UpdateProfile(new StaffProfile("Ada", "ADA@staff.test"), _at.AddHours(1)).ShouldBeFalse();
        member.UpdateProfile(new StaffProfile(null, null), _at.AddHours(1)).ShouldBeFalse(); // missing claims keep the stored values

        (member.DisplayName, member.Email, member.ProfileUpdatedAt).ShouldBe(("Ada", "ada@staff.test", _at));
    }

    [Theory]
    [InlineData("A")]
    [InlineData("ABCDEFGHI")]
    [InlineData("AB-1")]
    [InlineData("AB 1")]
    [InlineData("ÄB")]
    public void SetAmadeusSign_rejects_bad_formats(string sign)
    {
        var member = StaffMember.For("issuer", "object", _at);

        var result = member.SetAmadeusSign(sign);

        result.IsSuccess.ShouldBeFalse();
        result.Error.ShouldBe(StaffDirectoryFailure.Invalid);
        member.AmadeusSign.ShouldBeNull();
    }

    [Fact]
    public void SetAmadeusSign_uppercases_and_null_clears()
    {
        var member = StaffMember.For("issuer", "object", _at);

        member.SetAmadeusSign(" ab12 ").Value.ShouldBeTrue();
        member.AmadeusSign.ShouldBe("AB12");
        member.SetAmadeusSign("AB12").Value.ShouldBeFalse(); // the same sign: no change
        member.SetAmadeusSign(null).Value.ShouldBeTrue();
        member.AmadeusSign.ShouldBeNull();
        member.SetAmadeusSign(null).Value.ShouldBeFalse();
    }

    [Fact]
    public void A_profile_never_prints_its_personal_data() =>
        new StaffProfile("Ada Lovelace", "ada@staff.test").ToString().ShouldNotContain("Ada");
}
