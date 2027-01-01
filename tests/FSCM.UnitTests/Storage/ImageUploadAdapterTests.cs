using FSCM.API.Infrastructure;
using FSCM.Application.Features.Storage;
using Microsoft.AspNetCore.Http;

namespace FSCM.UnitTests.Storage;

[Trait("ProductionMethod", "ImageUploadExtensions.ToImageUploadAsync(this IFormFile? file, CancellationToken cancellationToken)")]
public sealed class ImageUploadAdapterTests
{
    private static byte[] Png => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 1, 2, 3];

    [Fact, Trait("CaseId", "IMAGE-ADAPTER-01"), Trait("Classification", "N")]
    public async Task Multipart_metadata_and_the_opened_stream_are_forwarded_without_buffering()
    {
        using var file = new FormFileDouble(Png, "photo.png", "image/png");
        await Check(file, "photo.png", "image/png", Png.Length);
    }

    [Fact, Trait("CaseId", "IMAGE-ADAPTER-02"), Trait("Classification", "N")]
    public async Task Filename_and_MIME_sanitization_are_left_to_the_application_service()
    {
        using var file = new FormFileDouble([0xFF, 0xD8, 0xFF, 0xE0], " ../photo.jpg ", " IMAGE/JPG ");
        await Check(file, " ../photo.jpg ", " IMAGE/JPG ", 4);
    }

    [Fact, Trait("CaseId", "IMAGE-ADAPTER-03"), Trait("Classification", "N")]
    public async Task The_returned_wrapper_owns_the_stream_until_async_disposal()
    {
        using var file = new FormFileDouble(Png, "photo.png", "image/png");
        var disposable = await file.ToImageUploadAsync(default);
        Assert.True(file.Stream.CanRead);
        Assert.Same(file.Stream, disposable.Upload.Content);
        ImageUpload converted = disposable;
        Assert.Same(disposable.Upload, converted);
        await disposable.DisposeAsync();
        Assert.False(file.Stream.CanRead);
        Assert.Equal(1, file.Opens);
    }

    [Fact, Trait("CaseId", "IMAGE-ADAPTER-04"), Trait("Classification", "A")]
    public async Task An_absent_multipart_file_returns_the_image_validation_error()
    {
        var error = await Assert.ThrowsAsync<ImageStorageException>(() => ImageUploadExtensions.ToImageUploadAsync(null, default));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Vui lòng chọn một tệp ảnh.", error.Message);
    }

    [Fact, Trait("CaseId", "IMAGE-ADAPTER-05"), Trait("Classification", "A")]
    public async Task An_empty_file_is_rejected_before_opening_its_stream()
    {
        using var file = new FormFileDouble([], "empty.png", "image/png");
        var error = await Assert.ThrowsAsync<ImageStorageException>(() => file.ToImageUploadAsync(default));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Vui lòng chọn một tệp ảnh.", error.Message);
        Assert.Equal(0, file.Opens);
        Assert.True(file.Stream.CanRead);
    }

    [Fact, Trait("CaseId", "IMAGE-ADAPTER-06"), Trait("Classification", "A")]
    public async Task A_stream_open_failure_is_propagated_without_a_second_attempt()
    {
        var failure = new IOException("Multipart stream unavailable");
        using var file = new FormFileDouble(Png, "photo.png", "image/png") { Failure = failure };
        var thrown = await Assert.ThrowsAsync<IOException>(() => file.ToImageUploadAsync(default));
        Assert.Same(failure, thrown);
        Assert.Equal(1, file.Opens);
        Assert.True(file.Stream.CanRead);
    }

    [Fact, Trait("CaseId", "IMAGE-ADAPTER-07"), Trait("Classification", "A")]
    public async Task An_absent_content_type_becomes_an_empty_value_for_application_validation()
    {
        using var file = new FormFileDouble(Png, "photo.png", null!);
        await Check(file, "photo.png", "", Png.Length);
    }

    [Fact, Trait("CaseId", "IMAGE-ADAPTER-08"), Trait("Classification", "B")]
    public async Task A_one_byte_file_is_converted_without_pretending_its_signature_was_validated()
    {
        using var file = new FormFileDouble([0x89], "short.png", "image/png");
        await Check(file, "short.png", "image/png", 1);
    }

    [Fact, Trait("CaseId", "IMAGE-ADAPTER-09"), Trait("Classification", "B")]
    public async Task Exactly_ten_MiB_is_forwarded_with_the_actual_file_length()
    {
        using var file = SizedFile(checked((int)ImageValidation.MaxBytes));
        await Check(file, "photo.png", "image/png", ImageValidation.MaxBytes);
    }

    [Fact, Trait("CaseId", "IMAGE-ADAPTER-10"), Trait("Classification", "B")]
    public async Task One_byte_above_the_service_limit_is_forwarded_with_its_true_size()
    {
        // This adapter converts metadata; ImageUploadService owns the 10 MiB rejection.
        // Unlike IMAGE-UPLOAD-07, this fixture's Length matches the real stream length.
        using var file = SizedFile(checked((int)ImageValidation.MaxBytes + 1));
        await Check(file, "photo.png", "image/png", ImageValidation.MaxBytes + 1);
    }

    private static FormFileDouble SizedFile(int size)
    {
        var bytes = new byte[size];
        Png.CopyTo(bytes, 0);
        return new(bytes, "photo.png", "image/png");
    }

    private static async Task Check(FormFileDouble file, string name, string contentType, long size)
    {
        await using var result = await file.ToImageUploadAsync(default);
        Assert.Same(file.Stream, result.Upload.Content);
        Assert.Equal(name, result.Upload.FileName);
        Assert.Equal(contentType, result.Upload.ContentType);
        Assert.Equal(size, result.Upload.SizeBytes);
        Assert.Equal(size, file.Length);
        Assert.Equal(1, file.Opens);
        Assert.Equal(0L, file.Stream.Position);
        Assert.True(file.Stream.CanRead);
    }

    private sealed class FormFileDouble(byte[] bytes, string fileName, string contentType) : IFormFile, IDisposable
    {
        internal MemoryStream Stream { get; } = new(bytes, writable: false);
        internal int Opens { get; private set; }
        internal Exception? Failure { get; init; }
        public string ContentType => contentType;
        public string ContentDisposition => "form-data";
        public IHeaderDictionary Headers { get; } = new HeaderDictionary();
        public long Length => bytes.LongLength;
        public string Name => "file";
        public string FileName => fileName;
        public Stream OpenReadStream()
        {
            Opens++;
            if (Failure is not null) throw Failure;
            return Stream;
        }
        public void CopyTo(Stream target) => throw new InvalidOperationException("Conversion must not buffer the stream.");
        public Task CopyToAsync(Stream target, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Conversion must not buffer the stream.");
        public void Dispose() => Stream.Dispose();
    }
}
