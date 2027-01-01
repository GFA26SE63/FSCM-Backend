using FSCM.Application.Features.Storage;

namespace FSCM.UnitTests.Storage;

[Trait("ProductionMethod", "ImageValidation.IsAllowedContentType(string? contentType)")]
public sealed class ImageContentTypeTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("IMAGE-TYPE-01", "image/jpeg")]
    [InlineData("IMAGE-TYPE-02", "image/jpg")]
    [InlineData("IMAGE-TYPE-03", "image/png")]
    [InlineData("IMAGE-TYPE-04", "image/webp")]
    [InlineData("IMAGE-TYPE-05", "  IMAGE/PNG  ")]
    public void Supported_image_types_and_trimmed_case_variants_are_accepted(string caseId, string type)
    {
        Assert.StartsWith("IMAGE-TYPE-", caseId);
        Assert.True(ImageValidation.IsAllowedContentType(type));
    }

    [Theory, Trait("Classification", "A")]
    [InlineData("IMAGE-TYPE-06", "application/pdf")]
    [InlineData("IMAGE-TYPE-07", "image/gif")]
    [InlineData("IMAGE-TYPE-08", "image/png; charset=utf-8")]
    public void Documents_unsupported_images_and_parameterized_types_are_rejected(string caseId, string type)
    {
        Assert.StartsWith("IMAGE-TYPE-", caseId);
        Assert.False(ImageValidation.IsAllowedContentType(type));
    }

    [Theory, Trait("Classification", "B")]
    [InlineData("IMAGE-TYPE-09", null)]
    [InlineData("IMAGE-TYPE-10", "")]
    public void An_absent_or_empty_declared_type_is_rejected(string caseId, string? type)
    {
        Assert.StartsWith("IMAGE-TYPE-", caseId);
        Assert.False(ImageValidation.IsAllowedContentType(type));
    }
}

[Trait("ReviewStatus", "Partial: incidental null-dereference cases removed; meaningful ten-case quota not established")]
[Trait("ProductionMethod", "ImageValidation.NormalizeContentType(string contentType)")]
public sealed class ImageContentTypeNormalizationTests
{
    // Canonical types, aliases and caller-supplied strings all use this trim/case mapping.
    [Theory, Trait("Classification", "N")]
    [InlineData("IMAGE-NORMALIZE-01", "image/jpg", "image/jpeg")]
    [InlineData("IMAGE-NORMALIZE-02", "  IMAGE/PNG  ", "image/png")]
    [InlineData("IMAGE-NORMALIZE-03", "application/pdf", "application/pdf")]
    [InlineData("IMAGE-NORMALIZE-05", "image/jpeg", "image/jpeg")]
    [InlineData("IMAGE-NORMALIZE-06", "  IMAGE/WEBP  ", "image/webp")]
    [InlineData("IMAGE-NORMALIZE-07", " Application/JSON ", "application/json")]
    public void The_alias_is_canonicalized_and_other_types_are_only_trimmed_and_lowercased(string caseId, string input, string expected)
    {
        Assert.StartsWith("IMAGE-NORMALIZE-", caseId);
        Assert.Equal(expected, ImageValidation.NormalizeContentType(input));
    }

    [Fact, Trait("CaseId", "IMAGE-NORMALIZE-04"), Trait("Classification", "B")]
    public void An_empty_type_stays_empty() => Assert.Equal("", ImageValidation.NormalizeContentType(""));

    // Retired incidental null-dereference case; no contract promises that rejection.

    [Theory, Trait("Classification", "B")]
    [InlineData("IMAGE-NORMALIZE-09", " \t ", "")]
    [InlineData("IMAGE-NORMALIZE-10", "A", "a")]
    public void Whitespace_only_and_single_character_strings_are_normalized_without_MIME_validation(string caseId, string input, string expected)
    {
        Assert.StartsWith("IMAGE-NORMALIZE-", caseId);
        Assert.Equal(expected, ImageValidation.NormalizeContentType(input));
    }
}

[Trait("ProductionMethod", "ImageValidation.SignatureMatches(ReadOnlySpan<byte> header, string contentType)")]
public sealed class ImageSignatureTests
{
    // Ten cases retain both WebP markers and each minimum header length.
    // The PNG-as-JPEG mismatch is exercised through ImageUploadService's rejection contract.
    [Theory, Trait("Classification", "N")]
    [InlineData("IMAGE-SIGNATURE-01", "FFD8FFE00010", " IMAGE/JPG ")]
    [InlineData("IMAGE-SIGNATURE-02", "89504E470D0A1A0A00010203", "image/png")]
    [InlineData("IMAGE-SIGNATURE-03", "52494646000000005745425000", "image/webp")]
    public void A_supported_signature_matches_its_declared_format(string caseId, string hex, string type) => AssertSignature(caseId, hex, type, true);

    [Theory, Trait("Classification", "A")]
    [InlineData("IMAGE-SIGNATURE-05", "89504E470D0A1A00", "image/png")]
    [InlineData("IMAGE-SIGNATURE-06", "004946460000000057454250", "image/webp")]
    [InlineData("IMAGE-SIGNATURE-07", "524946460000000057454200", "image/webp")]
    [InlineData("IMAGE-SIGNATURE-08", "89504E470D0A1A0A", "image/gif")]
    public void Renamed_corrupt_and_unsupported_files_do_not_match(string caseId, string hex, string type) => AssertSignature(caseId, hex, type, false);

    [Theory, Trait("Classification", "B")]
    [InlineData("IMAGE-SIGNATURE-09", "FFD8", "image/jpeg")]
    [InlineData("IMAGE-SIGNATURE-10", "89504E470D0A1A", "image/png")]
    [InlineData("IMAGE-SIGNATURE-11", "5249464600000000574542", "image/webp")]
    public void One_byte_below_each_minimum_signature_length_is_rejected(string caseId, string hex, string type) => AssertSignature(caseId, hex, type, false);

    private static void AssertSignature(string caseId, string hex, string type, bool expected)
    {
        Assert.StartsWith("IMAGE-SIGNATURE-", caseId);
        var bytes = Convert.FromHexString(hex);
        var before = bytes.ToArray();
        Assert.Equal(expected, ImageValidation.SignatureMatches(bytes, type));
        Assert.Equal(before, bytes);
    }
}

[Trait("ReviewStatus", "Partial: incidental null-dereference cases removed; meaningful ten-case quota not established")]
[Trait("ProductionMethod", "ImageValidation.ExtensionFor(string contentType)")]
public sealed class ImageExtensionTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("IMAGE-EXT-01", "image/jpeg", ".jpg")]
    [InlineData("IMAGE-EXT-02", "image/jpg", ".jpg")]
    [InlineData("IMAGE-EXT-03", "image/png", ".png")]
    [InlineData("IMAGE-EXT-04", "image/webp", ".webp")]
    [InlineData("IMAGE-EXT-05", " IMAGE/PNG ", ".png")]
    public void Supported_types_and_normalized_variants_have_the_expected_extension(string caseId, string type, string expected) =>
        AssertExtension(caseId, type, expected);

    [Theory, Trait("Classification", "A")]
    [InlineData("IMAGE-EXT-06", "application/pdf", ".bin")]
    [InlineData("IMAGE-EXT-07", "image/gif", ".bin")]
    public void Unsupported_types_use_the_binary_extension(string caseId, string type, string expected) => AssertExtension(caseId, type, expected);

    // Retired incidental null-dereference case; no contract promises that rejection.

    [Theory, Trait("Classification", "B")]
    [InlineData("IMAGE-EXT-09", "", ".bin")]
    [InlineData("IMAGE-EXT-10", " \t ", ".bin")]
    public void Empty_or_whitespace_only_types_have_no_image_extension(string caseId, string type, string expected) => AssertExtension(caseId, type, expected);

    private static void AssertExtension(string caseId, string type, string expected)
    {
        Assert.StartsWith("IMAGE-EXT-", caseId);
        Assert.Equal(expected, ImageValidation.ExtensionFor(type));
    }
}
