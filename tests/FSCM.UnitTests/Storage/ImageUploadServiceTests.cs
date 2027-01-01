using FSCM.Application.Features.Storage;

namespace FSCM.UnitTests.Storage;

[Trait("ProductionMethod", "ImageUploadService.ValidateAndUploadAsync(ImageCategory category, ImageUpload upload, CancellationToken cancellationToken)")]
public sealed class ImageUploadServiceTests
{
    private static byte[] Png => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 1, 2, 3];

    [Fact, Trait("CaseId", "IMAGE-UPLOAD-13"), Trait("Classification", "B")]
    public async Task A_filename_longer_than_255_characters_keeps_its_last_255_characters()
    {
        await AssertUpload(Png, new string('a', 256) + ".png", "image/png",
            new string('a', 251) + ".png", "image/png", ImageCategory.ProductImage);
    }

    [Fact, Trait("CaseId", "IMAGE-UPLOAD-02"), Trait("Classification", "N")]
    public async Task A_JPG_alias_is_normalized_and_path_components_are_removed()
    {
        byte[] bytes = [0xFF, 0xD8, 0xFF, 0xE0];
        await AssertUpload(bytes, " ../photo.jpg ", " IMAGE/JPG ", "photo.jpg", "image/jpeg", ImageCategory.ClaimEvidence);
    }

    [Fact, Trait("CaseId", "IMAGE-UPLOAD-03"), Trait("Classification", "A")]
    public async Task Unconfigured_storage_is_rejected_without_an_upload() =>
        await Reject(Png, Png.Length, "image/png", new RecordingStorage { IsConfigured = false }, "service_unavailable");

    [Fact, Trait("CaseId", "IMAGE-UPLOAD-04"), Trait("Classification", "A")]
    public async Task An_unsupported_declared_type_is_rejected_without_an_upload() =>
        await Reject(Png, Png.Length, "application/pdf", new RecordingStorage(), "validation_error");

    [Fact, Trait("CaseId", "IMAGE-UPLOAD-05"), Trait("Classification", "A")]
    public async Task A_header_that_disagrees_with_the_declared_type_is_rejected_without_an_upload() =>
        await Reject(Png, Png.Length, "image/jpeg", new RecordingStorage(), "validation_error");

    [Fact, Trait("CaseId", "IMAGE-UPLOAD-06"), Trait("Classification", "A")]
    public async Task Provider_failure_is_propagated_after_exactly_one_upload_attempt()
    {
        var failure = new InvalidOperationException("storage-unavailable");
        var storage = new RecordingStorage { Failure = failure };
        using var stream = new MemoryStream(Png);
        using var cancellation = new CancellationTokenSource();
        var service = new ImageUploadService(storage);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ValidateAndUploadAsync(
            ImageCategory.ProductImage, new(stream, "photo.png", "image/png", stream.Length), cancellation.Token));

        Assert.Same(failure, error);
        Assert.Equal(1, storage.Uploads);
        Assert.Equal(Png, storage.Bytes);
        Assert.Equal(cancellation.Token, storage.Token);
    }

    [Fact, Trait("CaseId", "IMAGE-UPLOAD-12"), Trait("Classification", "B")]
    public async Task An_allowed_declared_size_does_not_reject_a_larger_buffer_and_actual_size_is_forwarded()
    {
        var bytes = new byte[checked((int)ImageValidation.MaxBytes + 1)];
        Png.CopyTo(bytes, 0);
        using var stream = new MemoryStream(bytes);
        using var cancellation = new CancellationTokenSource();
        var storage = new RecordingStorage();
        var result = await new ImageUploadService(storage).ValidateAndUploadAsync(ImageCategory.ProductImage,
            new(stream, "photo.png", "image/png", ImageValidation.MaxBytes), cancellation.Token);
        Assert.Equal(new StoredImage("unit/blob", "photo.png", "image/png", ImageValidation.MaxBytes + 1), result);
        Assert.Equal(1, storage.Uploads); Assert.Equal(bytes, storage.Bytes);
        Assert.Equal(ImageValidation.MaxBytes + 1, storage.DeclaredSize);
        Assert.Equal(cancellation.Token, storage.Token); Assert.Equal(ImageCategory.ProductImage, storage.Category);
        Assert.Equal("photo.png", storage.FileName); Assert.Equal("image/png", storage.ContentType);
    }

    [Fact, Trait("CaseId", "IMAGE-UPLOAD-08"), Trait("Classification", "B")]
    public async Task Zero_declared_bytes_are_rejected_without_an_upload() =>
        await Reject([], 0, "image/png", new RecordingStorage(), "validation_error");

    [Fact, Trait("CaseId", "IMAGE-UPLOAD-09"), Trait("Classification", "B")]
    public async Task Exactly_ten_declared_MiB_is_accepted()
    {
        var bytes = new byte[checked((int)ImageValidation.MaxBytes)];
        Png.CopyTo(bytes, 0);
        await AssertUpload(bytes, "photo.png", "image/png", "photo.png", "image/png", ImageCategory.ProductImage);
    }

    [Fact, Trait("CaseId", "IMAGE-UPLOAD-10"), Trait("Classification", "B")]
    public async Task One_byte_above_ten_MiB_is_rejected_before_upload() =>
        await Reject(Png, ImageValidation.MaxBytes + 1, "image/png", new RecordingStorage(), "validation_error");

    private static async Task AssertUpload(byte[] bytes, string name, string type, string expectedName, string expectedType, ImageCategory category)
    {
        var storage = new RecordingStorage();
        using var stream = new MemoryStream(bytes);
        using var cancellation = new CancellationTokenSource();
        var service = new ImageUploadService(storage);

        var result = await service.ValidateAndUploadAsync(category, new(stream, name, type, bytes.Length), cancellation.Token);

        Assert.Equal(new StoredImage("unit/blob", expectedName, expectedType, bytes.Length), result);
        Assert.Equal(1, storage.Uploads);
        Assert.Equal(category, storage.Category);
        Assert.Equal(cancellation.Token, storage.Token);
        Assert.Equal(expectedName, storage.FileName);
        Assert.Equal(expectedType, storage.ContentType);
        Assert.Equal(bytes.Length, storage.DeclaredSize);
        Assert.Equal(bytes, storage.Bytes);
        Assert.True(stream.CanRead);
    }

    private static async Task Reject(byte[] bytes, long declaredSize, string type, RecordingStorage storage, string code)
    {
        using var stream = new MemoryStream(bytes);
        var service = new ImageUploadService(storage);
        var error = await Assert.ThrowsAsync<ImageStorageException>(() => service.ValidateAndUploadAsync(
            ImageCategory.ProductImage, new(stream, "photo.png", type, declaredSize), CancellationToken.None));
        Assert.Equal(code, error.Code);
        Assert.Equal(0, storage.Uploads);
        Assert.Null(storage.Bytes);
    }

    private sealed class RecordingStorage : IImageStorage
    {
        public bool IsConfigured { get; init; } = true;
        public Exception? Failure { get; init; }
        public int Uploads { get; private set; }
        public ImageCategory Category { get; private set; }
        public CancellationToken Token { get; private set; }
        public byte[]? Bytes { get; private set; }
        public string? FileName { get; private set; }
        public string? ContentType { get; private set; }
        public long DeclaredSize { get; private set; }
        public async Task<StoredImage> UploadAsync(ImageCategory category, ImageUpload upload, CancellationToken cancellationToken)
        {
            Uploads++;
            Category = category;
            Token = cancellationToken;
            FileName = upload.FileName;
            ContentType = upload.ContentType;
            DeclaredSize = upload.SizeBytes;
            using var buffer = new MemoryStream();
            await upload.Content.CopyToAsync(buffer, cancellationToken);
            Bytes = buffer.ToArray();
            if (Failure is not null) throw Failure;
            return new("unit/blob", upload.FileName, upload.ContentType, upload.SizeBytes);
        }
        public Task DeleteAsync(ImageCategory category, string key, CancellationToken ct) => throw new NotSupportedException();
        public string GetReadUrl(ImageCategory category, string key) => throw new NotSupportedException();
    }
}
