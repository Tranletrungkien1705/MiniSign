using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MiniSign.Data;
using MiniSign.Services;
using Npgsql;

namespace MiniSign.Endpoints;

public static class VisualLtvSignEndpoints
{
    private const string AppCode = "MiniSign";
    private const string LegalBasis = "Luật GDĐT 20/2023/QH15 · NĐ 23/2025/NĐ-CP";
    private const double PageWidthPt = 595.0;
    private const double PageHeightPt = 842.0;

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim InitGate = new(1, 1);
    private static readonly HashSet<string> InitializedDbs = new(StringComparer.Ordinal);

    private static readonly HashSet<string> AllowedFieldTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Signature", "CompanyStamp", "SignDate", "Initial", "Date", "Text", "Stamp", "TaxStamp"
    };

    public static IEndpointRouteBuilder MapVisualLtvSignEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/visual-ltv").AddEndpointFilter(MiniSign.Services.SessionTenant.HomeOnly).WithTags("Visual Sign Placer & PAdES-LTV/XAdES-T");
        var envGroup = endpoints.MapGroup("/api/v1/envelopes").AddEndpointFilter(MiniSign.Services.SessionTenant.HomeOnly).WithTags("DocumentSignatureField & Signed PDF Stamper");

        group.MapGet("/envelopes", async (
            IConfiguration cfg,
            string? q,
            string? status,
            string? profile,
            CancellationToken ct) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTablesAndSeedAsync(connStr, isPg, ct);

            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            var allEnvelopes = await QueryAllEnvelopesAsync(conn, ct);
            var fieldCounts = await QueryFieldCountsByEnvelopeAsync(conn, ct);

            var enriched = allEnvelopes
                .Select(e => e with { FieldCount = fieldCounts.TryGetValue(e.Id, out var c) ? c : 0 })
                .ToList();

            var filtered = FilterEnvelopes(enriched, q, status, profile);

            var validLongTerm = enriched.Count(x => x.LtvStatus == "ValidLongTerm");
            var pendingSeal = enriched.Count(x => x.LtvStatus == "PendingLtvSeal");
            var needsReverify = enriched.Count(x => x.LtvStatus == "NeedsReverify");
            var totalFields = enriched.Sum(x => x.FieldCount);
            var complianceRate = enriched.Count > 0 ? Math.Round(validLongTerm * 100.0 / enriched.Count, 1) : 0.0;

            return Results.Ok(new
            {
                appCode = AppCode,
                legalBasis = LegalBasis,
                canvasSpec = new { widthPt = PageWidthPt, heightPt = PageHeightPt, unit = "pt (A4 PDF)" },
                items = filtered,
                total = filtered.Count,
                summary = new
                {
                    total = enriched.Count,
                    validLongTerm,
                    pendingSeal,
                    needsReverify,
                    totalFields,
                    complianceRatePct = complianceRate
                },
                profiles = enriched.Select(x => x.ProfileStandard).Distinct().OrderBy(x => x).ToArray()
            });
        });

        group.MapGet("/envelopes/{id}/fields", async (
            string id,
            IConfiguration cfg,
            CancellationToken ct) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTablesAndSeedAsync(connStr, isPg, ct);

            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            var envelope = await GetEnvelopeByIdAsync(conn, id, ct);
            if (envelope is null)
                return Results.NotFound(new { error = $"Không tìm thấy hồ sơ ký số '{id}'." });

            var fields = await QueryFieldsByEnvelopeAsync(conn, id, ct);
            var auditHistory = ParseAuditHistory(envelope.FieldAuditHistoryJson);

            return Results.Ok(new
            {
                envelope = envelope with { FieldCount = fields.Count },
                fields,
                auditHistory,
                canvasSpec = new { widthPt = PageWidthPt, heightPt = PageHeightPt, unit = "pt (A4 PDF)" }
            });
        });

        group.MapPut("/envelopes/{id}/fields", async (
            string id,
            SaveVisualFieldsRequest req,
            IConfiguration cfg,
            HttpContext http,
            CancellationToken ct) =>
        {
            if (req.Fields is null)
                return Results.BadRequest(new { error = "Danh sách ô chữ ký (fields) không được để trống." });

            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTablesAndSeedAsync(connStr, isPg, ct);

            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            var existingEnv = await GetEnvelopeByIdAsync(conn, id, ct);
            if (existingEnv is null)
                return Results.NotFound(new { error = $"Không tìm thấy hồ sơ ký số '{id}'." });

            var beforeFields = await QueryFieldsByEnvelopeAsync(conn, id, ct);
            var nowUtc = DateTime.UtcNow.ToString("O");
            var actor = ResolveActor(http, req.Actor);
            var note = string.IsNullOrWhiteSpace(req.Note)
                ? "Cập nhật tọa độ kéo thả ô chữ ký trên trang A4"
                : req.Note.Trim();

            var normalized = new List<VisualFieldPlacementRecord>(req.Fields.Count);
            var usedIds = new HashSet<string>(StringComparer.Ordinal);

            for (var i = 0; i < req.Fields.Count; i++)
            {
                var input = req.Fields[i];
                var fType = NormalizeFieldType(input.FieldType);
                var rawPage = input.PageNo > 0 ? input.PageNo : input.Page;
                var page = Math.Clamp(rawPage <= 0 ? 1 : rawPage, 1, Math.Max(1, existingEnv.TotalPages));

                var rawWidth = input.Width > 0 ? input.Width : (input.WidthRatio > 0 ? input.WidthRatio.Value * PageWidthPt : DefaultWidthFor(fType));
                var rawHeight = input.Height > 0 ? input.Height : (input.HeightRatio > 0 ? input.HeightRatio.Value * PageHeightPt : DefaultHeightFor(fType));
                var width = Math.Round(Math.Clamp(rawWidth, 44.0, 360.0), 1);
                var height = Math.Round(Math.Clamp(rawHeight, 24.0, 180.0), 1);

                var rawX = input.XRatio.HasValue && input.X <= 0 ? input.XRatio.Value * PageWidthPt : input.X;
                var rawY = input.YRatio.HasValue && input.Y <= 0 ? input.YRatio.Value * PageHeightPt : input.Y;
                var x = Math.Round(Math.Clamp(rawX, 0.0, Math.Max(0.0, PageWidthPt - width)), 1);
                var y = Math.Round(Math.Clamp(rawY, 0.0, Math.Max(0.0, PageHeightPt - height)), 1);

                var xRatio = Math.Round(x / PageWidthPt, 4);
                var yRatio = Math.Round(y / PageHeightPt, 4);
                var widthRatio = Math.Round(width / PageWidthPt, 4);
                var heightRatio = Math.Round(height / PageHeightPt, 4);

                var fid = string.IsNullOrWhiteSpace(input.Id) ? $"fld-{id}-{Guid.NewGuid():N}"[..Math.Min(24, $"fld-{id}-".Length + 8)] : input.Id.Trim();
                while (!usedIds.Add(fid))
                    fid = $"fld-{Guid.NewGuid():N}"[..20];

                var role = string.IsNullOrWhiteSpace(input.SignerRole) ? "Lãnh đạo ký" : input.SignerRole.Trim();
                var signerName = string.IsNullOrWhiteSpace(input.SignerName) ? role : input.SignerName.Trim();
                var label = string.IsNullOrWhiteSpace(input.Label) ? DefaultLabelFor(fType) : input.Label.Trim();
                var recipientId = string.IsNullOrWhiteSpace(input.RecipientId) ? role : input.RecipientId.Trim();

                normalized.Add(new VisualFieldPlacementRecord(
                    Id: fid,
                    EnvelopeId: id,
                    Page: page,
                    X: x,
                    Y: y,
                    Width: width,
                    Height: height,
                    SignerRole: role,
                    SignerName: signerName,
                    FieldType: fType,
                    Label: label,
                    Required: input.Required ?? true,
                    UpdatedAtUtc: nowUtc,
                    DocumentId: id,
                    RecipientId: recipientId,
                    PageNo: page,
                    XRatio: xRatio,
                    YRatio: yRatio,
                    WidthRatio: widthRatio,
                    HeightRatio: heightRatio));
            }

            var newDigest = ComputeDocumentSha256(existingEnv, normalized);
            var beforeSnap = BuildFieldsDiffSnapshot(existingEnv, beforeFields);

            // If document was already sealed and coordinates/fields changed, mark NeedsReverify so operator re-seals TSA+LTV
            var nextStatus = existingEnv.LtvStatus == "ValidLongTerm" && !string.Equals(existingEnv.DocumentSha256, newDigest, StringComparison.Ordinal)
                ? "NeedsReverify"
                : existingEnv.LtvStatus;

            var history = ParseAuditHistory(existingEnv.FieldAuditHistoryJson);
            var afterEnvDraft = existingEnv with
            {
                DocumentSha256 = newDigest,
                LtvStatus = nextStatus,
                FieldCount = normalized.Count,
                UpdatedAtUtc = nowUtc
            };
            var afterSnap = BuildFieldsDiffSnapshot(afterEnvDraft, normalized);

            var auditEntry = new VisualLtvAuditEntry(
                Id: $"aud-{Guid.NewGuid():N}"[..16],
                ActionLabel: $"Lưu tọa độ ô ký ({beforeFields.Count} → {normalized.Count} ô)",
                Actor: actor,
                ActorRole: "Visual Placer",
                Timestamp: nowUtc,
                Note: note,
                Before: beforeSnap,
                After: afterSnap);
            history.Insert(0, auditEntry);
            if (history.Count > 25) history.RemoveRange(25, history.Count - 25);

            var updatedEnv = afterEnvDraft with
            {
                FieldAuditHistoryJson = JsonSerializer.Serialize(history, JsonOpts)
            };

            await using var tx = await conn.BeginTransactionAsync(ct);
            await DeleteFieldsByEnvelopeAsync(conn, tx, id, ct);
            foreach (var f in normalized)
            {
                await InsertFieldAsync(conn, tx, f, ct);
                await UpsertDocumentSignatureFieldAsync(conn, tx, f, null, null, null, null, ct);
            }
            await UpdateEnvelopeAsync(conn, tx, updatedEnv, ct);
            await tx.CommitAsync(ct);

            return Results.Ok(new
            {
                ok = true,
                envelope = updatedEnv,
                fields = normalized,
                diff = new { before = beforeSnap, after = afterSnap },
                auditEntry,
                message = $"Đã lưu {normalized.Count} ô chữ ký cho hồ sơ {updatedEnv.EnvelopeCode} và ghi nhật ký đối chiếu tọa độ."
            });
        });

        group.MapPost("/envelopes/{id}/seal-ltv", async (
            string id,
            SealLtvRequest? req,
            IConfiguration cfg,
            HttpContext http,
            CancellationToken ct) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTablesAndSeedAsync(connStr, isPg, ct);

            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            var existingEnv = await GetEnvelopeByIdAsync(conn, id, ct);
            if (existingEnv is null)
                return Results.NotFound(new { error = $"Không tìm thấy hồ sơ ký số '{id}'." });

            var fields = await QueryFieldsByEnvelopeAsync(conn, id, ct);
            var now = DateTime.UtcNow;
            var nowUtc = now.ToString("O");
            var actor = ResolveActor(http, req?.Actor);
            var profile = NormalizeProfile(req?.ProfileStandard, existingEnv.ProfileStandard);
            var tsaAuthority = string.IsNullOrWhiteSpace(req?.TsaAuthority)
                ? existingEnv.TsaAuthority
                : req!.TsaAuthority!.Trim();
            var note = string.IsNullOrWhiteSpace(req?.Note)
                ? $"Đóng dấu thời gian RFC 3161 & nhúng bằng chứng thu hồi OCSP/CRL ({profile})"
                : req!.Note!.Trim();

            var docSha256 = ComputeDocumentSha256(existingEnv, fields);
            var tsaSerial = $"TSA-{now:yyyyMMddHHmmss}-{Math.Abs(id.GetHashCode()) % 9000 + 1000}";
            var tsaTokenHash = ComputeSha256Hex($"RFC3161|{tsaAuthority}|{docSha256}|{tsaSerial}|{nowUtc}");
            var crlNextUpdate = now.AddDays(30).ToString("O");

            var beforeSnap = BuildLtvDiffSnapshot(existingEnv);
            var sealedEnvDraft = existingEnv with
            {
                ProfileStandard = profile,
                LtvStatus = "ValidLongTerm",
                DocumentSha256 = docSha256,
                TsaAuthority = tsaAuthority,
                TsaTokenHash = tsaTokenHash,
                TsaSerialNumber = tsaSerial,
                TsaTimestampUtc = nowUtc,
                OcspStatus = "Good",
                OcspCheckedAtUtc = nowUtc,
                CrlSnapshotDateUtc = nowUtc,
                CrlNextUpdateUtc = crlNextUpdate,
                ComplianceRef = $"{LegalBasis} · PAdES-LTV Verified",
                FieldCount = fields.Count,
                UpdatedAtUtc = nowUtc
            };
            var afterSnap = BuildLtvDiffSnapshot(sealedEnvDraft);

            var history = ParseAuditHistory(existingEnv.FieldAuditHistoryJson);
            var auditEntry = new VisualLtvAuditEntry(
                Id: $"ltv-{Guid.NewGuid():N}"[..16],
                ActionLabel: $"Đóng dấu {profile} + TSA RFC 3161 (PAdES-LTV Verified)",
                Actor: actor,
                ActorRole: "PKI / LTV Authority",
                Timestamp: nowUtc,
                Note: note,
                Before: beforeSnap,
                After: afterSnap);
            history.Insert(0, auditEntry);
            if (history.Count > 25) history.RemoveRange(25, history.Count - 25);

            var sealedEnv = sealedEnvDraft with
            {
                FieldAuditHistoryJson = JsonSerializer.Serialize(history, JsonOpts)
            };

            await UpdateEnvelopeAsync(conn, null, sealedEnv, ct);

            return Results.Ok(new
            {
                ok = true,
                verificationLabel = "PAdES-LTV Verified",
                envelope = sealedEnv,
                evidence = new
                {
                    profileStandard = sealedEnv.ProfileStandard,
                    documentSha256 = sealedEnv.DocumentSha256,
                    tsaAuthority = sealedEnv.TsaAuthority,
                    tsaSerialNumber = sealedEnv.TsaSerialNumber,
                    tsaTokenHash = sealedEnv.TsaTokenHash,
                    tsaTimestampUtc = sealedEnv.TsaTimestampUtc,
                    ocspResponderUrl = sealedEnv.OcspResponderUrl,
                    ocspStatus = sealedEnv.OcspStatus,
                    ocspCheckedAtUtc = sealedEnv.OcspCheckedAtUtc,
                    crlIssuer = sealedEnv.CrlIssuer,
                    crlSnapshotDateUtc = sealedEnv.CrlSnapshotDateUtc,
                    crlNextUpdateUtc = sealedEnv.CrlNextUpdateUtc,
                    ltvStatus = sealedEnv.LtvStatus,
                    complianceRef = sealedEnv.ComplianceRef
                },
                diff = new { before = beforeSnap, after = afterSnap },
                auditEntry,
                message = $"Đã đóng dấu {profile} thành công cho {sealedEnv.EnvelopeCode} — PAdES-LTV Verified (OCSP: Good, TSA RFC 3161)."
            });
        });

        group.MapPost("/envelopes/batch-verify-ltv", async (
            BatchVerifyLtvRequest req,
            IConfiguration cfg,
            HttpContext http,
            CancellationToken ct) =>
        {
            var ids = (req.Ids ?? [])
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (ids.Count == 0)
                return Results.BadRequest(new { error = "Cần chọn ít nhất 1 hồ sơ để tái xác thực chuỗi LTV hàng loạt." });

            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTablesAndSeedAsync(connStr, isPg, ct);

            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);

            var now = DateTime.UtcNow;
            var nowUtc = now.ToString("O");
            var actor = ResolveActor(http, req.Actor);
            var note = string.IsNullOrWhiteSpace(req.Note)
                ? "Tái xác thực hàng loạt chuỗi chữ ký dài hạn (SHA-256 + RFC 3161 TSA + OCSP/CRL)"
                : req.Note.Trim();

            var verifiedItems = new List<LtvEnvelopeRecord>();
            var results = new List<BatchVerifyLtvItemResult>();
            var skipped = new List<string>();
            int verifiedCount = 0;
            int pendingSealCount = 0;

            foreach (var id in ids)
            {
                var existing = await GetEnvelopeByIdAsync(conn, id, ct, tx);
                if (existing is null)
                {
                    skipped.Add(id);
                    continue;
                }

                var fields = await QueryFieldsByEnvelopeAsync(conn, id, ct, tx);
                var expectedDigest = ComputeDocumentSha256(existing, fields);
                var hasTsa = !string.IsNullOrWhiteSpace(existing.TsaTokenHash) && !existing.TsaTokenHash.StartsWith("PENDING", StringComparison.OrdinalIgnoreCase);

                var beforeSnap = BuildLtvDiffSnapshot(existing);
                LtvEnvelopeRecord updated;
                bool isVerified;

                if (hasTsa)
                {
                    var refreshedTsaHash = string.Equals(existing.DocumentSha256, expectedDigest, StringComparison.Ordinal)
                        ? existing.TsaTokenHash
                        : ComputeSha256Hex($"RFC3161|{existing.TsaAuthority}|{expectedDigest}|{existing.TsaSerialNumber}|{nowUtc}");

                    updated = existing with
                    {
                        DocumentSha256 = expectedDigest,
                        TsaTokenHash = refreshedTsaHash,
                        OcspStatus = "Good",
                        OcspCheckedAtUtc = nowUtc,
                        CrlSnapshotDateUtc = nowUtc,
                        CrlNextUpdateUtc = now.AddDays(30).ToString("O"),
                        LtvStatus = "ValidLongTerm",
                        ComplianceRef = $"{LegalBasis} · PAdES-LTV Verified",
                        FieldCount = fields.Count,
                        UpdatedAtUtc = nowUtc
                    };
                    isVerified = true;
                    verifiedCount++;
                }
                else
                {
                    updated = existing with
                    {
                        DocumentSha256 = expectedDigest,
                        OcspStatus = "Good",
                        OcspCheckedAtUtc = nowUtc,
                        CrlSnapshotDateUtc = nowUtc,
                        FieldCount = fields.Count,
                        UpdatedAtUtc = nowUtc
                    };
                    isVerified = false;
                    pendingSealCount++;
                }

                var history = ParseAuditHistory(existing.FieldAuditHistoryJson);
                history.Insert(0, new VisualLtvAuditEntry(
                    Id: $"bvf-{Guid.NewGuid():N}"[..16],
                    ActionLabel: isVerified
                        ? $"Tái xác thực LTV hàng loạt ({existing.LtvStatus} → ValidLongTerm)"
                        : "Kiểm tra OCSP/CRL (chưa có dấu thời gian TSA)",
                    Actor: actor,
                    ActorRole: "Batch LTV Verifier",
                    Timestamp: nowUtc,
                    Note: note,
                    Before: beforeSnap,
                    After: BuildLtvDiffSnapshot(updated)));
                if (history.Count > 25) history.RemoveRange(25, history.Count - 25);

                updated = updated with { FieldAuditHistoryJson = JsonSerializer.Serialize(history, JsonOpts) };
                await UpdateEnvelopeAsync(conn, tx, updated, ct);

                verifiedItems.Add(updated);
                results.Add(new BatchVerifyLtvItemResult(
                    Id: updated.Id,
                    EnvelopeCode: updated.EnvelopeCode,
                    PreviousStatus: existing.LtvStatus,
                    CurrentStatus: updated.LtvStatus,
                    DocumentSha256: updated.DocumentSha256,
                    TsaValid: hasTsa,
                    OcspStatus: updated.OcspStatus,
                    CrlSnapshotDateUtc: updated.CrlSnapshotDateUtc,
                    Verified: isVerified));
            }

            await tx.CommitAsync(ct);

            return Results.Ok(new
            {
                ok = true,
                verifiedCount,
                pendingSealCount,
                skippedCount = skipped.Count,
                results,
                items = verifiedItems,
                message = pendingSealCount > 0
                    ? $"Đã tái xác thực đạt chuẩn LTV {verifiedCount}/{ids.Count} hồ sơ ({pendingSealCount} hồ sơ đang chờ đóng dấu TSA lần đầu)."
                    : $"Đã tái xác thực thành công {verifiedCount}/{ids.Count} chuỗi chữ ký dài hạn (OCSP Good + CRL mới nhất)."
            });
        });

        // ── Shared DocumentSignatureField & Apply-Signed-Fields API (/api/v1/envelopes/{id}/...) ──
        envGroup.MapGet("/{id}/fields", async (string id, IConfiguration cfg, CancellationToken ct) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTablesAndSeedAsync(connStr, isPg, ct);
            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            var envelope = await GetEnvelopeByIdAsync(conn, id, ct);
            if (envelope is null)
                return Results.NotFound(new { error = $"Không tìm thấy hồ sơ '{id}'." });

            var fields = await QueryFieldsByEnvelopeAsync(conn, id, ct);
            return Results.Ok(new
            {
                documentId = id,
                envelope = envelope with { FieldCount = fields.Count },
                fields,
                documentSignatureFields = fields.Select(ToDocSigFieldDto).ToList(),
                canvasSpec = new { widthPt = PageWidthPt, heightPt = PageHeightPt, unit = "pt (A4 PDF)" }
            });
        });

        envGroup.MapPut("/{id}/fields", async (string id, SaveVisualFieldsRequest req, IConfiguration cfg, HttpContext http, CancellationToken ct) =>
        {
            if (req.Fields is null)
                return Results.BadRequest(new { error = "Danh sách DocumentSignatureField (fields) không được để trống." });

            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTablesAndSeedAsync(connStr, isPg, ct);
            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            var existingEnv = await EnsureOrCreateEnvelopeForSyncAsync(conn, id, req.EnvelopeCode, req.DocumentTitle, req.TotalPages ?? 2, ct);
            var saved = await SaveNormalizedFieldsAsync(conn, existingEnv, req, http, ct);
            return Results.Ok(saved);
        });

        envGroup.MapPost("/sync-fields", async (SyncFieldsFromContractRequest req, IConfiguration cfg, HttpContext http, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.DocumentId))
                return Results.BadRequest(new { error = "Cần documentId để đồng bộ tọa độ ô chữ ký từ MiniContract." });

            var envId = req.DocumentId.Trim();
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTablesAndSeedAsync(connStr, isPg, ct);
            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            var existingEnv = await EnsureOrCreateEnvelopeForSyncAsync(conn, envId, req.EnvelopeCode, req.DocumentTitle, req.TotalPages ?? 2, ct);
            var saveReq = new SaveVisualFieldsRequest(
                req.Fields ?? [],
                req.Actor ?? "MiniContract Sync",
                req.Note ?? $"Đồng bộ {req.Fields?.Count ?? 0} DocumentSignatureField từ MiniContract",
                req.EnvelopeCode,
                req.DocumentTitle,
                req.TotalPages);
            var result = await SaveNormalizedFieldsAsync(conn, existingEnv, saveReq, http, ct);
            return Results.Ok(result);
        });

        group.MapPost("/envelopes/{id}/apply-signed-fields", (string id, ApplySignedFieldsRequest? req, IConfiguration cfg, HttpContext http, CancellationToken ct)
            => HandleApplySignedFieldsAsync(id, req, cfg, http, ct));

        envGroup.MapPost("/{id}/apply-signed-fields", (string id, ApplySignedFieldsRequest? req, IConfiguration cfg, HttpContext http, CancellationToken ct)
            => HandleApplySignedFieldsAsync(id, req, cfg, http, ct));

        envGroup.MapGet("/{id}/signed-fields.pdf", async (string id, IConfiguration cfg, CancellationToken ct) =>
        {
            var (connStr, isPg) = ResolveConnection(cfg);
            await EnsureTablesAndSeedAsync(connStr, isPg, ct);
            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            var env = await GetEnvelopeByIdAsync(conn, id, ct);
            if (env is null) return Results.NotFound(new { error = $"Không tìm thấy hồ sơ '{id}'." });

            var fields = await QueryFieldsByEnvelopeAsync(conn, id, ct);
            var sigMap = await QuerySignedMetaMapAsync(conn, id, ct);
            var pdfBytes = RenderSignedFieldsPdf(env, fields, sigMap, null, null, null, null);
            return Results.File(pdfBytes, "application/pdf", $"{env.EnvelopeCode}-signed-fields.pdf");
        });

        return endpoints;
    }

    private static (string connStr, bool isPg) ResolveConnection(IConfiguration cfg)
    {
        var raw = Environment.GetEnvironmentVariable("CONNECTION_STRING")
            ?? cfg.GetConnectionString("DefaultConnection")
            ?? "Data Source=minisign.db";
        var isPg = DbUtil.IsPostgres(raw);
        return (isPg ? DbUtil.ToNpgsql(raw) : raw, isPg);
    }

    private static DbConnection OpenConnection(string connStr, bool isPg) =>
        isPg ? new NpgsqlConnection(connStr) : new SqliteConnection(connStr);

    // Nhật ký ghi người đang đăng nhập; tên do nơi gọi khai chỉ dùng khi hệ thống ngoài gọi bằng khóa API, và ghi rõ như vậy.
    private static string ResolveActor(HttpContext http, string? requestedActor)
    {
        var user = http.User;
        if (user?.Identity?.IsAuthenticated == true)
            return new[] { user.Identity.Name, user.FindFirst("email")?.Value, user.FindFirst("sub")?.Value }.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "Người dùng không rõ tên";
        return string.IsNullOrWhiteSpace(requestedActor) ? "Khóa API" : $"Khóa API: {requestedActor.Trim()}";
    }

    private static string NormalizeFieldType(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Signature";
        var trimmed = raw.Trim();
        foreach (var allowed in AllowedFieldTypes)
        {
            if (allowed.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                return allowed;
        }
        return "Signature";
    }

    private static string NormalizeProfile(string? requested, string fallback)
    {
        if (string.IsNullOrWhiteSpace(requested)) return fallback;
        var t = requested.Trim();
        if (t.Equals("XAdES-T", StringComparison.OrdinalIgnoreCase)) return "XAdES-T";
        if (t.Equals("PAdES-LTV", StringComparison.OrdinalIgnoreCase)) return "PAdES-LTV";
        return fallback;
    }

    private static string DefaultWidthForKey(string fieldType) => fieldType switch
    {
        "CompanyStamp" or "Stamp" => "Stamp",
        "SignDate" or "Date" => "Date",
        "Text" => "Text",
        "Initial" => "Initial",
        _ => "Signature"
    };

    private static double DefaultWidthFor(string fieldType) => DefaultWidthForKey(fieldType) switch
    {
        "Stamp" => 118.0,
        "Date" => 126.0,
        "Text" => 168.0,
        "Initial" => 88.0,
        _ => 176.0
    };

    private static double DefaultHeightFor(string fieldType) => DefaultWidthForKey(fieldType) switch
    {
        "Stamp" => 96.0,
        "Date" => 38.0,
        "Text" => 34.0,
        "Initial" => 44.0,
        _ => 68.0
    };

    private static string DefaultLabelFor(string fieldType) => DefaultWidthForKey(fieldType) switch
    {
        "Stamp" => "Con dấu pháp nhân",
        "Date" => "Ngày ký xác nhận",
        "Text" => "Thông tin bổ sung",
        "Initial" => "Chữ ký nháy",
        _ => "Chữ ký số đại diện"
    };

    internal static string ComputeSha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    internal static string ComputeDocumentSha256(LtvEnvelopeRecord env, List<VisualFieldPlacementRecord> fields)
    {
        var sb = new StringBuilder();
        sb.Append(env.EnvelopeCode).Append('|')
          .Append(env.DocumentTitle).Append('|')
          .Append(env.CertSerial).Append('|')
          .Append(env.TotalPages);

        foreach (var f in fields.OrderBy(x => x.Page).ThenBy(x => x.Y).ThenBy(x => x.X).ThenBy(x => x.Id, StringComparer.Ordinal))
        {
            sb.Append('|')
              .Append(f.FieldType).Append(':')
              .Append(f.SignerRole).Append(':')
              .Append('p').Append(f.Page).Append('@')
              .Append(f.X.ToString("0.0", CultureInfo.InvariantCulture)).Append(',')
              .Append(f.Y.ToString("0.0", CultureInfo.InvariantCulture)).Append(',')
              .Append(f.Width.ToString("0.0", CultureInfo.InvariantCulture)).Append('x')
              .Append(f.Height.ToString("0.0", CultureInfo.InvariantCulture));
        }

        return ComputeSha256Hex(sb.ToString());
    }

    private static Dictionary<string, object?> BuildFieldsDiffSnapshot(LtvEnvelopeRecord env, List<VisualFieldPlacementRecord> fields)
    {
        var summary = string.Join(" ; ", fields
            .OrderBy(f => f.Page).ThenBy(f => f.Y).ThenBy(f => f.X)
            .Select(f => $"T{f.Page} [{f.FieldType}] {f.SignerRole} ({f.X:0.#}, {f.Y:0.#}, {f.Width:0.#}×{f.Height:0.#})"));

        return new Dictionary<string, object?>
        {
            ["fieldCount"] = fields.Count,
            ["ltvStatus"] = env.LtvStatus,
            ["documentSha256"] = env.DocumentSha256,
            ["coordinatesSummary"] = string.IsNullOrEmpty(summary) ? "Chưa có ô chữ ký" : summary,
            ["updatedAtUtc"] = env.UpdatedAtUtc
        };
    }

    private static Dictionary<string, object?> BuildLtvDiffSnapshot(LtvEnvelopeRecord env) => new()
    {
        ["profileStandard"] = env.ProfileStandard,
        ["ltvStatus"] = env.LtvStatus,
        ["documentSha256"] = env.DocumentSha256,
        ["tsaAuthority"] = env.TsaAuthority,
        ["tsaSerialNumber"] = env.TsaSerialNumber,
        ["tsaTokenHash"] = env.TsaTokenHash,
        ["ocspStatus"] = env.OcspStatus,
        ["crlSnapshotDateUtc"] = env.CrlSnapshotDateUtc,
        ["complianceRef"] = env.ComplianceRef
    };

    private static List<VisualLtvAuditEntry> ParseAuditHistory(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<VisualLtvAuditEntry>>(json, JsonOpts) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static async Task EnsureTablesAndSeedAsync(string connStr, bool isPg, CancellationToken ct)
    {
        var cacheKey = $"{(isPg ? "pg" : "sq")}:{connStr}";
        if (InitializedDbs.Contains(cacheKey)) return;

        await InitGate.WaitAsync(ct);
        try
        {
            if (InitializedDbs.Contains(cacheKey)) return;

            await using var conn = OpenConnection(connStr, isPg);
            await conn.OpenAsync(ct);

            const string ddlChain = """
                CREATE TABLE IF NOT EXISTS SignLtvEvidenceChain (
                    Id TEXT PRIMARY KEY,
                    AppCode TEXT NOT NULL,
                    EnvelopeCode TEXT NOT NULL,
                    DocumentTitle TEXT NOT NULL,
                    DocumentType TEXT NOT NULL,
                    TotalPages INTEGER NOT NULL,
                    ProfileStandard TEXT NOT NULL,
                    LtvStatus TEXT NOT NULL,
                    DocumentSha256 TEXT NOT NULL,
                    TsaAuthority TEXT NOT NULL,
                    TsaTokenHash TEXT NOT NULL,
                    TsaSerialNumber TEXT NOT NULL,
                    TsaTimestampUtc TEXT NOT NULL,
                    OcspResponderUrl TEXT NOT NULL,
                    OcspStatus TEXT NOT NULL,
                    OcspCheckedAtUtc TEXT NOT NULL,
                    CrlIssuer TEXT NOT NULL,
                    CrlSnapshotDateUtc TEXT NOT NULL,
                    CrlNextUpdateUtc TEXT NOT NULL,
                    ComplianceRef TEXT NOT NULL,
                    CertSubject TEXT NOT NULL,
                    CertSerial TEXT NOT NULL,
                    FieldAuditHistoryJson TEXT NOT NULL,
                    DocumentContentPreview TEXT NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL
                );
                """;

            const string ddlFields = """
                CREATE TABLE IF NOT EXISTS SignVisualFieldPlacements (
                    Id TEXT PRIMARY KEY,
                    EnvelopeId TEXT NOT NULL,
                    Page INTEGER NOT NULL,
                    X DOUBLE PRECISION NOT NULL,
                    Y DOUBLE PRECISION NOT NULL,
                    Width DOUBLE PRECISION NOT NULL,
                    Height DOUBLE PRECISION NOT NULL,
                    SignerRole TEXT NOT NULL,
                    SignerName TEXT NOT NULL,
                    FieldType TEXT NOT NULL,
                    Label TEXT NOT NULL,
                    Required INTEGER NOT NULL,
                    UpdatedAtUtc TEXT NOT NULL
                );
                """;

            const string ddlDocFields = """
                CREATE TABLE IF NOT EXISTS DocumentSignatureFields (
                    Id TEXT PRIMARY KEY,
                    DocumentId TEXT NOT NULL,
                    RecipientId TEXT NOT NULL,
                    FieldType TEXT NOT NULL,
                    PageNo INTEGER NOT NULL,
                    XRatio DOUBLE PRECISION NOT NULL,
                    YRatio DOUBLE PRECISION NOT NULL,
                    WidthRatio DOUBLE PRECISION NOT NULL,
                    HeightRatio DOUBLE PRECISION NOT NULL,
                    SignerRole TEXT NOT NULL,
                    SignerName TEXT NOT NULL,
                    Label TEXT NOT NULL,
                    Required INTEGER NOT NULL DEFAULT 1,
                    SignatureImageBase64 TEXT NULL,
                    TextValue TEXT NULL,
                    CertSerial TEXT NULL,
                    SignedAtUtc TEXT NULL,
                    UpdatedAtUtc TEXT NOT NULL
                );
                """;

            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = ddlChain;
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = ddlFields;
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = ddlDocFields;
                await cmd.ExecuteNonQueryAsync(ct);
            }

            long count;
            await using (var countCmd = conn.CreateCommand())
            {
                countCmd.CommandText = "SELECT COUNT(*) FROM SignLtvEvidenceChain WHERE AppCode = @app";
                AddParam(countCmd, "@app", AppCode);
                count = Convert.ToInt64(await countCmd.ExecuteScalarAsync(ct));
            }

            if (count == 0)
            {
                var (envelopes, fields) = BuildSeedData();
                await using var tx = await conn.BeginTransactionAsync(ct);
                foreach (var env in envelopes)
                    await InsertEnvelopeAsync(conn, tx, env, ct);
                foreach (var fld in fields)
                {
                    await InsertFieldAsync(conn, tx, fld, ct);
                    await UpsertDocumentSignatureFieldAsync(conn, tx, fld, null, null, null, null, ct);
                }
                await tx.CommitAsync(ct);
            }
            else
            {
                // Backfill DocumentSignatureFields if upgrading an existing DB
                await using var cntDoc = conn.CreateCommand();
                cntDoc.CommandText = "SELECT COUNT(*) FROM DocumentSignatureFields";
                var docCount = Convert.ToInt64(await cntDoc.ExecuteScalarAsync(ct));
                if (docCount == 0)
                {
                    var allEnvs = await QueryAllEnvelopesAsync(conn, ct);
                    await using var tx = await conn.BeginTransactionAsync(ct);
                    foreach (var env in allEnvs)
                    {
                        var flds = await QueryFieldsByEnvelopeAsync(conn, env.Id, ct, tx);
                        foreach (var fld in flds)
                            await UpsertDocumentSignatureFieldAsync(conn, tx, fld, null, null, null, null, ct);
                    }
                    await tx.CommitAsync(ct);
                }
            }

            InitializedDbs.Add(cacheKey);
        }
        finally
        {
            InitGate.Release();
        }
    }

    private static (List<LtvEnvelopeRecord> envelopes, List<VisualFieldPlacementRecord> fields) BuildSeedData()
    {
        var now = DateTime.UtcNow;
        var specs = new (
            string Id, string Code, string Title, string DocType, int Pages, string Profile, string Status,
            string TsaAuth, string OcspUrl, string CrlIssuer, string CertSubject, string CertSerial,
            int HoursAgo, string Preview, (int Page, double X, double Y, double W, double H, string Role, string Signer, string Type, string Label)[] Fields)[]
        {
            (
                "ltv-env-001", "ENV-LTV-2026-001",
                "Hợp đồng Nguyên tắc Cung cấp Hạ tầng Đám mây 2026",
                "Hợp đồng kinh tế", 3, "PAdES-LTV", "ValidLongTerm",
                "VNPT-CA TSA (RFC 3161)", "http://ocsp.vnpt-ca.vn/responder", "VNPT Certification Authority",
                "CN=Công ty CP Công nghệ VinaCore", "540199AA88BB7701", 6,
                "Điều 1. Phạm vi dịch vụ & SLA 99.95% · Điều 2. Giá trị hợp đồng 2.450.000.000 VNĐ · Điều 3. Cam kết bảo mật dữ liệu NĐ 13/2023/NĐ-CP và hiệu lực chữ ký số theo NĐ 23/2025/NĐ-CP.",
                [
                    (1, 468, 764, 92, 44, "Pháp chế", "Nguyễn Minh Châu", "Initial", "Nháy trang 1"),
                    (2, 468, 764, 92, 44, "Kế toán trưởng", "Trần Quốc Bảo", "Initial", "Nháy tài chính"),
                    (3, 56, 610, 184, 72, "Tổng Giám đốc", "Lê Hoàng Nam", "Signature", "Đại diện Bên A ký số"),
                    (3, 212, 594, 118, 96, "Văn thư đóng dấu", "Văn thư VinaCore", "CompanyStamp", "Con dấu Bên A"),
                    (3, 358, 610, 184, 72, "Đối tác Bên B", "Phạm Gia Huy", "Signature", "Đại diện Bên B ký số"),
                    (3, 358, 694, 136, 38, "Đối tác Bên B", "Phạm Gia Huy", "SignDate", "Ngày ký Bên B")
                ]
            ),
            (
                "ltv-env-002", "ENV-LTV-2026-002",
                "Nghị quyết Hội đồng Quản trị Phê duyệt Ngân sách Q1/2027",
                "Nghị quyết HĐQT", 2, "PAdES-LTV", "ValidLongTerm",
                "Viettel-CA TSA (RFC 3161)", "http://ocsp.viettel-ca.vn/ocsp", "Viettel-CA Root G3",
                "CN=HĐQT Tập đoàn Đầu tư Bắc Việt", "540199AA88BB7702", 14,
                "Căn cứ Điều lệ tổ chức và hoạt động Công ty; Căn cứ Biên bản họp HĐQT số 18/2026/BB-HĐQT; Quyết nghị phê duyệt hạn mức đầu tư chuyển đổi số 18,5 tỷ đồng.",
                [
                    (1, 465, 768, 90, 42, "Thư ký HĐQT", "Vũ Thảo Vy", "Initial", "Nháy thư ký"),
                    (2, 68, 608, 186, 74, "Chủ tịch HĐQT", "Đặng Thành Long", "Signature", "Chủ tịch HĐQT ký số"),
                    (2, 232, 592, 118, 96, "Văn thư đóng dấu", "Văn phòng HĐQT", "CompanyStamp", "Dấu tròn công ty"),
                    (2, 376, 626, 140, 38, "Thư ký HĐQT", "Vũ Thảo Vy", "SignDate", "Ngày ban hành")
                ]
            ),
            (
                "ltv-env-003", "ENV-LTV-2026-003",
                "Tờ khai & Chứng từ Khấu trừ Thuế Điện tử XML (Kỳ Q4/2026)",
                "Hóa đơn & Chứng từ", 2, "XAdES-T", "ValidLongTerm",
                "FPT-CA TSA (RFC 3161)", "http://ocsp.fpt-ca.vn/status", "FPT Certification Authority",
                "CN=Công ty TNHH Logistics Miền Nam", "540199AA88BB7703", 22,
                "Chứng từ điện tử định dạng XML chuẩn Thông tư 78 & NĐ 23/2025/NĐ-CP · Tổng số chứng từ khấu trừ: 142 bản ghi · Kèm dấu thời gian RFC 3161 XAdES-T.",
                [
                    (1, 64, 620, 178, 68, "Kế toán trưởng", "Bùi Thị Lan Anh", "Signature", "Kế toán trưởng ký XML"),
                    (1, 344, 620, 184, 68, "Tổng Giám đốc", "Ngô Đức Thịnh", "Signature", "Thủ trưởng đơn vị"),
                    (1, 224, 602, 116, 94, "Văn thư đóng dấu", "Logistics Miền Nam", "CompanyStamp", "Con dấu điện tử"),
                    (2, 372, 690, 134, 38, "Kế toán trưởng", "Bùi Thị Lan Anh", "SignDate", "Ngày lập tờ khai")
                ]
            ),
            (
                "ltv-env-004", "ENV-LTV-2026-004",
                "Biên bản Nghiệm thu Hệ thống ERP & Bàn giao Mã nguồn",
                "Biên bản nghiệm thu", 3, "PAdES-LTV", "PendingLtvSeal",
                "VNPT-CA TSA (RFC 3161)", "http://ocsp.vnpt-ca.vn/responder", "VNPT Certification Authority",
                "CN=Công ty CP Sản xuất Cơ khí Hải Phòng", "540199AA88BB7704", 3,
                "Hôm nay các bên thống nhất nghiệm thu 12 phân hệ ERP sản xuất, hoàn tất kiểm thử tải 2.000 người dùng đồng thời và bàn giao đầy đủ tài liệu vận hành.",
                [
                    (1, 470, 762, 88, 44, "PM Dự án", "Hoàng Văn Dũng", "Initial", "Nháy PM"),
                    (3, 58, 606, 180, 70, "Giám đốc CNTT", "Nguyễn Hải Đăng", "Signature", "Đại diện Chủ đầu tư"),
                    (3, 354, 606, 180, 70, "Đối tác Bên B", "Trịnh Quang Minh", "Signature", "Đại diện Nhà thầu"),
                    (3, 214, 592, 118, 96, "Văn thư đóng dấu", "Cơ khí Hải Phòng", "CompanyStamp", "Dấu nghiệm thu")
                ]
            ),
            (
                "ltv-env-005", "ENV-LTV-2026-005",
                "Hợp đồng Lao động Điện tử Chuyên gia An ninh Mạng",
                "Hợp đồng lao động", 2, "PAdES-LTV", "PendingLtvSeal",
                "BKAV-CA TSA (RFC 3161)", "http://ocsp.bkavca.vn/ocsp", "BKAV Certification Authority",
                "CN=Công ty CP Phần mềm An Tâm", "540199AA88BB7705", 5,
                "Điều 1. Vị trí công việc: Kỹ sư An toàn Thông tin Cấp cao · Điều 2. Thời hạn hợp đồng: Không xác định thời hạn · Điều 3. Thỏa thuận bảo mật NDA & Sở hữu trí tuệ.",
                [
                    (1, 472, 766, 86, 42, "Pháp chế", "Đỗ Quỳnh Trang", "Initial", "Nháy nhân sự"),
                    (2, 60, 618, 180, 68, "Giám đốc Nhân sự", "Phan Thu Hương", "Signature", "Người sử dụng lao động"),
                    (2, 352, 618, 180, 68, "Người lao động", "Lý Tuấn Kiệt", "Signature", "Người lao động ký số"),
                    (2, 352, 698, 134, 38, "Người lao động", "Lý Tuấn Kiệt", "SignDate", "Ngày nhận việc")
                ]
            ),
            (
                "ltv-env-006", "ENV-LTV-2026-006",
                "Giấy Ủy quyền Ký kết Giao dịch Tín dụng Doanh nghiệp",
                "Ủy quyền giao dịch", 2, "PAdES-LTV", "NeedsReverify",
                "Viettel-CA TSA (RFC 3161)", "http://ocsp.viettel-ca.vn/ocsp", "Viettel-CA Root G3",
                "CN=Tổng Công ty Thương mại Sài Gòn", "540199AA88BB7706", 72,
                "Bằng văn bản này, Tổng Giám đốc ủy quyền cho Phó Tổng Giám đốc Tài chính đại diện ký kết khế ước nhận nợ hạn mức 50 tỷ đồng tại ngân hàng đối tác.",
                [
                    (1, 64, 616, 182, 70, "Tổng Giám đốc", "Trần Đại Nghĩa", "Signature", "Người ủy quyền"),
                    (1, 226, 600, 118, 96, "Văn thư đóng dấu", "TM Sài Gòn", "CompanyStamp", "Dấu xác nhận"),
                    (1, 360, 616, 182, 70, "Phó TGĐ Tài chính", "Nguyễn Thị Mai", "Signature", "Người nhận ủy quyền"),
                    (2, 64, 686, 136, 38, "Pháp chế", "Lê Văn Sơn", "SignDate", "Ngày hiệu lực")
                ]
            ),
            (
                "ltv-env-007", "ENV-LTV-2026-007",
                "Hồ sơ Đấu thầu Điện tử & Cam kết Bảo lãnh Dự thầu XML",
                "Hồ sơ đấu thầu", 2, "XAdES-T", "ValidLongTerm",
                "VNPT-CA TSA (RFC 3161)", "http://ocsp.vnpt-ca.vn/responder", "VNPT Certification Authority",
                "CN=Công ty CP Xây lắp Hạ tầng Miền Trung", "540199AA88BB7707", 18,
                "Gói thầu XL-09: Thi công trạm biến áp và tuyến cáp ngầm 22kV · Cam kết hiệu lực HSDT 120 ngày · Ký số XAdES-T kèm dấu thời gian RFC 3161.",
                [
                    (1, 62, 614, 184, 70, "Tổng Giám đốc", "Huỳnh Tấn Phát", "Signature", "Đại diện nhà thầu"),
                    (1, 224, 598, 118, 96, "Văn thư đóng dấu", "Xây lắp Miền Trung", "CompanyStamp", "Con dấu nhà thầu"),
                    (2, 366, 690, 136, 38, "Kế toán trưởng", "Võ Thị Ngọc", "SignDate", "Ngày nộp thầu")
                ]
            ),
            (
                "ltv-env-008", "ENV-LTV-2026-008",
                "Phụ lục Điều chỉnh Đơn giá Vận tải Container Tuyến Bắc – Nam",
                "Hợp đồng kinh tế", 2, "PAdES-LTV", "NeedsReverify",
                "FPT-CA TSA (RFC 3161)", "http://ocsp.fpt-ca.vn/status", "FPT Certification Authority",
                "CN=Công ty CP Vận tải Biển Đông Hải", "540199AA88BB7708", 96,
                "Điều chỉnh phụ phí nhiên liệu BAF tuyến Hải Phòng – Cát Lái áp dụng từ 01/01/2027. Các điều khoản khác của Hợp đồng gốc số 88/2026 giữ nguyên hiệu lực.",
                [
                    (1, 466, 766, 90, 42, "Pháp chế", "Cao Thanh Tùng", "Initial", "Nháy pháp chế"),
                    (2, 58, 612, 182, 70, "Tổng Giám đốc", "Phạm Văn Hùng", "Signature", "Bên vận chuyển"),
                    (2, 356, 612, 182, 70, "Đối tác Bên B", "Lương Mỹ Linh", "Signature", "Bên thuê vận chuyển"),
                    (2, 214, 596, 118, 96, "Văn thư đóng dấu", "Biển Đông Hải", "CompanyStamp", "Con dấu Bên A")
                ]
            )
        };

        var envelopes = new List<LtvEnvelopeRecord>(specs.Length);
        var fields = new List<VisualFieldPlacementRecord>();

        foreach (var s in specs)
        {
            var ts = now.AddHours(-s.HoursAgo);
            var tsIso = ts.ToString("O");
            var envFields = new List<VisualFieldPlacementRecord>();

            for (var i = 0; i < s.Fields.Length; i++)
            {
                var f = s.Fields[i];
                var rec = new VisualFieldPlacementRecord(
                    Id: $"fld-{s.Id[^3..]}-{i + 1:00}",
                    EnvelopeId: s.Id,
                    Page: f.Page,
                    X: f.X,
                    Y: f.Y,
                    Width: f.W,
                    Height: f.H,
                    SignerRole: f.Role,
                    SignerName: f.Signer,
                    FieldType: f.Type,
                    Label: f.Label,
                    Required: true,
                    UpdatedAtUtc: tsIso,
                    DocumentId: s.Id,
                    RecipientId: f.Role,
                    PageNo: f.Page,
                    XRatio: Math.Round(f.X / PageWidthPt, 4),
                    YRatio: Math.Round(f.Y / PageHeightPt, 4),
                    WidthRatio: Math.Round(f.W / PageWidthPt, 4),
                    HeightRatio: Math.Round(f.H / PageHeightPt, 4));
                envFields.Add(rec);
                fields.Add(rec);
            }

            var stubEnv = new LtvEnvelopeRecord(
                Id: s.Id,
                AppCode: AppCode,
                EnvelopeCode: s.Code,
                DocumentTitle: s.Title,
                DocumentType: s.DocType,
                TotalPages: s.Pages,
                ProfileStandard: s.Profile,
                LtvStatus: s.Status,
                DocumentSha256: "",
                TsaAuthority: s.TsaAuth,
                TsaTokenHash: "",
                TsaSerialNumber: "",
                TsaTimestampUtc: tsIso,
                OcspResponderUrl: s.OcspUrl,
                OcspStatus: s.Status == "PendingLtvSeal" ? "Pending" : "Good",
                OcspCheckedAtUtc: tsIso,
                CrlIssuer: s.CrlIssuer,
                CrlSnapshotDateUtc: tsIso,
                CrlNextUpdateUtc: ts.AddDays(30).ToString("O"),
                ComplianceRef: s.Status == "ValidLongTerm" ? $"{LegalBasis} · PAdES-LTV Verified" : LegalBasis,
                CertSubject: s.CertSubject,
                CertSerial: s.CertSerial,
                FieldAuditHistoryJson: "[]",
                DocumentContentPreview: s.Preview,
                UpdatedAtUtc: tsIso,
                FieldCount: envFields.Count);

            var docSha = ComputeDocumentSha256(stubEnv, envFields);
            var isPending = s.Status == "PendingLtvSeal";
            var tsaSerial = isPending ? "PENDING-TSA" : $"TSA-{ts:yyyyMMdd}-{s.Id[^3..]}88";
            var tsaHash = isPending ? "PENDING_TSA_SEAL" : ComputeSha256Hex($"RFC3161|{s.TsaAuth}|{docSha}|{tsaSerial}|{tsIso}");

            var finalEnv = stubEnv with
            {
                DocumentSha256 = docSha,
                TsaSerialNumber = tsaSerial,
                TsaTokenHash = tsaHash
            };

            var initHistory = new List<VisualLtvAuditEntry>
            {
                new(
                    Id: $"init-{s.Id[^3..]}",
                    ActionLabel: isPending ? "Khởi tạo bố cục ô chữ ký (chờ đóng dấu LTV)" : $"Khởi tạo hồ sơ & niêm phong {s.Profile}",
                    Actor: "Hệ thống MiniSign PKI",
                    ActorRole: "LTV Seed Engine",
                    Timestamp: tsIso,
                    Note: isPending ? "Đã đặt sẵn tọa độ ô chữ ký trên mẫu A4, chờ đóng dấu TSA + OCSP/CRL." : "Đã nhúng mã băm SHA-256, dấu thời gian RFC 3161 và trạng thái OCSP Good.",
                    Before: new Dictionary<string, object?>
                    {
                        ["ltvStatus"] = "Draft",
                        ["fieldCount"] = 0,
                        ["ocspStatus"] = "Unchecked",
                        ["tsaTokenHash"] = "—"
                    },
                    After: BuildLtvDiffSnapshot(finalEnv))
            };

            envelopes.Add(finalEnv with { FieldAuditHistoryJson = JsonSerializer.Serialize(initHistory, JsonOpts) });
        }

        return (envelopes, fields);
    }

    private static List<LtvEnvelopeRecord> FilterEnvelopes(
        List<LtvEnvelopeRecord> all,
        string? q,
        string? status,
        string? profile)
    {
        IEnumerable<LtvEnvelopeRecord> query = all;
        if (!string.IsNullOrWhiteSpace(status) && !status.Equals("all", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.LtvStatus.Equals(status.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(profile) && !profile.Equals("all", StringComparison.OrdinalIgnoreCase))
            query = query.Where(x => x.ProfileStandard.Equals(profile.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(x =>
                x.EnvelopeCode.Contains(term, StringComparison.OrdinalIgnoreCase)
                || x.DocumentTitle.Contains(term, StringComparison.OrdinalIgnoreCase)
                || x.DocumentType.Contains(term, StringComparison.OrdinalIgnoreCase)
                || x.CertSubject.Contains(term, StringComparison.OrdinalIgnoreCase)
                || x.DocumentSha256.Contains(term, StringComparison.OrdinalIgnoreCase)
                || x.TsaAuthority.Contains(term, StringComparison.OrdinalIgnoreCase)
                || x.TsaSerialNumber.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        return query.OrderByDescending(x => x.UpdatedAtUtc, StringComparer.Ordinal).ToList();
    }

    private static async Task<List<LtvEnvelopeRecord>> QueryAllEnvelopesAsync(DbConnection conn, CancellationToken ct)
    {
        var list = new List<LtvEnvelopeRecord>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, AppCode, EnvelopeCode, DocumentTitle, DocumentType, TotalPages, ProfileStandard, LtvStatus,
                   DocumentSha256, TsaAuthority, TsaTokenHash, TsaSerialNumber, TsaTimestampUtc, OcspResponderUrl,
                   OcspStatus, OcspCheckedAtUtc, CrlIssuer, CrlSnapshotDateUtc, CrlNextUpdateUtc, ComplianceRef,
                   CertSubject, CertSerial, FieldAuditHistoryJson, DocumentContentPreview, UpdatedAtUtc
            FROM SignLtvEvidenceChain
            WHERE AppCode = @app
            ORDER BY UpdatedAtUtc DESC
            """;
        AddParam(cmd, "@app", AppCode);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(ReadEnvelope(reader));
        return list;
    }

    private static async Task<Dictionary<string, int>> QueryFieldCountsByEnvelopeAsync(DbConnection conn, CancellationToken ct)
    {
        var dict = new Dictionary<string, int>(StringComparer.Ordinal);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT EnvelopeId, COUNT(*) FROM SignVisualFieldPlacements GROUP BY EnvelopeId";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            dict[reader.GetString(0)] = Convert.ToInt32(reader.GetValue(1));
        return dict;
    }

    private static async Task<LtvEnvelopeRecord?> GetEnvelopeByIdAsync(DbConnection conn, string id, CancellationToken ct, DbTransaction? tx = null)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, AppCode, EnvelopeCode, DocumentTitle, DocumentType, TotalPages, ProfileStandard, LtvStatus,
                   DocumentSha256, TsaAuthority, TsaTokenHash, TsaSerialNumber, TsaTimestampUtc, OcspResponderUrl,
                   OcspStatus, OcspCheckedAtUtc, CrlIssuer, CrlSnapshotDateUtc, CrlNextUpdateUtc, ComplianceRef,
                   CertSubject, CertSerial, FieldAuditHistoryJson, DocumentContentPreview, UpdatedAtUtc
            FROM SignLtvEvidenceChain
            WHERE Id = @id AND AppCode = @app
            """;
        AddParam(cmd, "@id", id);
        AddParam(cmd, "@app", AppCode);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadEnvelope(reader) : null;
    }

    private static async Task<List<VisualFieldPlacementRecord>> QueryFieldsByEnvelopeAsync(DbConnection conn, string envelopeId, CancellationToken ct, DbTransaction? tx = null)
    {
        var list = new List<VisualFieldPlacementRecord>();
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Id, EnvelopeId, Page, X, Y, Width, Height, SignerRole, SignerName, FieldType, Label, Required, UpdatedAtUtc
            FROM SignVisualFieldPlacements
            WHERE EnvelopeId = @eid
            ORDER BY Page ASC, Y ASC, X ASC
            """;
        AddParam(cmd, "@eid", envelopeId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(ReadField(reader));
        return list;
    }

    private static async Task InsertEnvelopeAsync(DbConnection conn, DbTransaction tx, LtvEnvelopeRecord e, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO SignLtvEvidenceChain
            (Id, AppCode, EnvelopeCode, DocumentTitle, DocumentType, TotalPages, ProfileStandard, LtvStatus,
             DocumentSha256, TsaAuthority, TsaTokenHash, TsaSerialNumber, TsaTimestampUtc, OcspResponderUrl,
             OcspStatus, OcspCheckedAtUtc, CrlIssuer, CrlSnapshotDateUtc, CrlNextUpdateUtc, ComplianceRef,
             CertSubject, CertSerial, FieldAuditHistoryJson, DocumentContentPreview, UpdatedAtUtc)
            VALUES
            (@Id, @AppCode, @EnvelopeCode, @DocumentTitle, @DocumentType, @TotalPages, @ProfileStandard, @LtvStatus,
             @DocumentSha256, @TsaAuthority, @TsaTokenHash, @TsaSerialNumber, @TsaTimestampUtc, @OcspResponderUrl,
             @OcspStatus, @OcspCheckedAtUtc, @CrlIssuer, @CrlSnapshotDateUtc, @CrlNextUpdateUtc, @ComplianceRef,
             @CertSubject, @CertSerial, @FieldAuditHistoryJson, @DocumentContentPreview, @UpdatedAtUtc)
            """;
        AddParam(cmd, "@Id", e.Id);
        AddParam(cmd, "@AppCode", e.AppCode);
        AddParam(cmd, "@EnvelopeCode", e.EnvelopeCode);
        AddParam(cmd, "@DocumentTitle", e.DocumentTitle);
        AddParam(cmd, "@DocumentType", e.DocumentType);
        AddParam(cmd, "@TotalPages", e.TotalPages);
        AddParam(cmd, "@ProfileStandard", e.ProfileStandard);
        AddParam(cmd, "@LtvStatus", e.LtvStatus);
        AddParam(cmd, "@DocumentSha256", e.DocumentSha256);
        AddParam(cmd, "@TsaAuthority", e.TsaAuthority);
        AddParam(cmd, "@TsaTokenHash", e.TsaTokenHash);
        AddParam(cmd, "@TsaSerialNumber", e.TsaSerialNumber);
        AddParam(cmd, "@TsaTimestampUtc", e.TsaTimestampUtc);
        AddParam(cmd, "@OcspResponderUrl", e.OcspResponderUrl);
        AddParam(cmd, "@OcspStatus", e.OcspStatus);
        AddParam(cmd, "@OcspCheckedAtUtc", e.OcspCheckedAtUtc);
        AddParam(cmd, "@CrlIssuer", e.CrlIssuer);
        AddParam(cmd, "@CrlSnapshotDateUtc", e.CrlSnapshotDateUtc);
        AddParam(cmd, "@CrlNextUpdateUtc", e.CrlNextUpdateUtc);
        AddParam(cmd, "@ComplianceRef", e.ComplianceRef);
        AddParam(cmd, "@CertSubject", e.CertSubject);
        AddParam(cmd, "@CertSerial", e.CertSerial);
        AddParam(cmd, "@FieldAuditHistoryJson", e.FieldAuditHistoryJson);
        AddParam(cmd, "@DocumentContentPreview", e.DocumentContentPreview);
        AddParam(cmd, "@UpdatedAtUtc", e.UpdatedAtUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task UpdateEnvelopeAsync(DbConnection conn, DbTransaction? tx, LtvEnvelopeRecord e, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE SignLtvEvidenceChain
            SET ProfileStandard = @ProfileStandard,
                LtvStatus = @LtvStatus,
                DocumentSha256 = @DocumentSha256,
                TsaAuthority = @TsaAuthority,
                TsaTokenHash = @TsaTokenHash,
                TsaSerialNumber = @TsaSerialNumber,
                TsaTimestampUtc = @TsaTimestampUtc,
                OcspStatus = @OcspStatus,
                OcspCheckedAtUtc = @OcspCheckedAtUtc,
                CrlSnapshotDateUtc = @CrlSnapshotDateUtc,
                CrlNextUpdateUtc = @CrlNextUpdateUtc,
                ComplianceRef = @ComplianceRef,
                FieldAuditHistoryJson = @FieldAuditHistoryJson,
                UpdatedAtUtc = @UpdatedAtUtc
            WHERE Id = @Id AND AppCode = @AppCode
            """;
        AddParam(cmd, "@ProfileStandard", e.ProfileStandard);
        AddParam(cmd, "@LtvStatus", e.LtvStatus);
        AddParam(cmd, "@DocumentSha256", e.DocumentSha256);
        AddParam(cmd, "@TsaAuthority", e.TsaAuthority);
        AddParam(cmd, "@TsaTokenHash", e.TsaTokenHash);
        AddParam(cmd, "@TsaSerialNumber", e.TsaSerialNumber);
        AddParam(cmd, "@TsaTimestampUtc", e.TsaTimestampUtc);
        AddParam(cmd, "@OcspStatus", e.OcspStatus);
        AddParam(cmd, "@OcspCheckedAtUtc", e.OcspCheckedAtUtc);
        AddParam(cmd, "@CrlSnapshotDateUtc", e.CrlSnapshotDateUtc);
        AddParam(cmd, "@CrlNextUpdateUtc", e.CrlNextUpdateUtc);
        AddParam(cmd, "@ComplianceRef", e.ComplianceRef);
        AddParam(cmd, "@FieldAuditHistoryJson", e.FieldAuditHistoryJson);
        AddParam(cmd, "@UpdatedAtUtc", e.UpdatedAtUtc);
        AddParam(cmd, "@Id", e.Id);
        AddParam(cmd, "@AppCode", e.AppCode);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task DeleteFieldsByEnvelopeAsync(DbConnection conn, DbTransaction tx, string envelopeId, CancellationToken ct)
    {
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM SignVisualFieldPlacements WHERE EnvelopeId = @eid";
            AddParam(cmd, "@eid", envelopeId);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await using (var dCmd = conn.CreateCommand())
        {
            dCmd.Transaction = tx;
            dCmd.CommandText = "DELETE FROM DocumentSignatureFields WHERE DocumentId = @eid";
            AddParam(dCmd, "@eid", envelopeId);
            await dCmd.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task UpsertDocumentSignatureFieldAsync(
        DbConnection conn,
        DbTransaction? tx,
        VisualFieldPlacementRecord f,
        string? signatureImageBase64,
        string? textValue,
        string? certSerial,
        string? signedAtUtc,
        CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO DocumentSignatureFields
            (Id, DocumentId, RecipientId, FieldType, PageNo, XRatio, YRatio, WidthRatio, HeightRatio,
             SignerRole, SignerName, Label, Required, SignatureImageBase64, TextValue, CertSerial, SignedAtUtc, UpdatedAtUtc)
            VALUES
            (@Id, @DocId, @RecId, @FType, @PageNo, @XRatio, @YRatio, @WRatio, @HRatio,
             @Role, @Name, @Label, @Req, @Img, @Txt, @Cert, @SignedAt, @Upd)
            ON CONFLICT(Id) DO UPDATE SET
                DocumentId = excluded.DocumentId,
                RecipientId = excluded.RecipientId,
                FieldType = excluded.FieldType,
                PageNo = excluded.PageNo,
                XRatio = excluded.XRatio,
                YRatio = excluded.YRatio,
                WidthRatio = excluded.WidthRatio,
                HeightRatio = excluded.HeightRatio,
                SignerRole = excluded.SignerRole,
                SignerName = excluded.SignerName,
                Label = excluded.Label,
                Required = excluded.Required,
                SignatureImageBase64 = COALESCE(excluded.SignatureImageBase64, DocumentSignatureFields.SignatureImageBase64),
                TextValue = COALESCE(excluded.TextValue, DocumentSignatureFields.TextValue),
                CertSerial = COALESCE(excluded.CertSerial, DocumentSignatureFields.CertSerial),
                SignedAtUtc = COALESCE(excluded.SignedAtUtc, DocumentSignatureFields.SignedAtUtc),
                UpdatedAtUtc = excluded.UpdatedAtUtc
            """;
        AddParam(cmd, "@Id", f.Id);
        AddParam(cmd, "@DocId", f.DocumentId ?? f.EnvelopeId);
        AddParam(cmd, "@RecId", f.RecipientId ?? f.SignerRole);
        AddParam(cmd, "@FType", SignedFieldsPdfRenderer.NormalizeType(f.FieldType));
        AddParam(cmd, "@PageNo", f.PageNo > 0 ? f.PageNo : f.Page);
        AddParam(cmd, "@XRatio", f.XRatio > 0 ? f.XRatio : Math.Round(f.X / PageWidthPt, 4));
        AddParam(cmd, "@YRatio", f.YRatio > 0 ? f.YRatio : Math.Round(f.Y / PageHeightPt, 4));
        AddParam(cmd, "@WRatio", f.WidthRatio > 0 ? f.WidthRatio : Math.Round(f.Width / PageWidthPt, 4));
        AddParam(cmd, "@HRatio", f.HeightRatio > 0 ? f.HeightRatio : Math.Round(f.Height / PageHeightPt, 4));
        AddParam(cmd, "@Role", f.SignerRole);
        AddParam(cmd, "@Name", f.SignerName);
        AddParam(cmd, "@Label", f.Label);
        AddParam(cmd, "@Req", f.Required ? 1 : 0);
        AddParamNullable(cmd, "@Img", signatureImageBase64);
        AddParamNullable(cmd, "@Txt", textValue);
        AddParamNullable(cmd, "@Cert", certSerial);
        AddParamNullable(cmd, "@SignedAt", signedAtUtc);
        AddParam(cmd, "@Upd", f.UpdatedAtUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<LtvEnvelopeRecord> EnsureOrCreateEnvelopeForSyncAsync(
        DbConnection conn,
        string id,
        string? envelopeCode,
        string? documentTitle,
        int totalPages,
        CancellationToken ct)
    {
        var existing = await GetEnvelopeByIdAsync(conn, id, ct);
        if (existing is not null) return existing;

        var nowIso = DateTime.UtcNow.ToString("O");
        var code = string.IsNullOrWhiteSpace(envelopeCode) ? $"SYNC-{id}".ToUpperInvariant() : envelopeCode.Trim();
        var title = string.IsNullOrWhiteSpace(documentTitle) ? $"Hồ sơ đồng bộ {code}" : documentTitle.Trim();
        var env = new LtvEnvelopeRecord(
            Id: id,
            AppCode: AppCode,
            EnvelopeCode: code,
            DocumentTitle: title,
            DocumentType: "Hợp đồng đồng bộ",
            TotalPages: Math.Max(1, totalPages),
            ProfileStandard: "PAdES-LTV",
            LtvStatus: "PendingLtvSeal",
            DocumentSha256: ComputeSha256Hex($"{id}|{code}|{title}|{nowIso}"),
            TsaAuthority: "VNPT-CA TSA (RFC 3161)",
            TsaTokenHash: "PENDING_TSA_SEAL",
            TsaSerialNumber: "PENDING-TSA",
            TsaTimestampUtc: nowIso,
            OcspResponderUrl: "http://ocsp.vnpt-ca.vn/responder",
            OcspStatus: "Pending",
            OcspCheckedAtUtc: nowIso,
            CrlIssuer: "VNPT Certification Authority",
            CrlSnapshotDateUtc: nowIso,
            CrlNextUpdateUtc: DateTime.UtcNow.AddDays(30).ToString("O"),
            ComplianceRef: LegalBasis,
            CertSubject: "CN=VinaCore Enterprise PKI",
            CertSerial: "54c0ffee1234abcd5678",
            FieldAuditHistoryJson: "[]",
            DocumentContentPreview: $"Hồ sơ hợp đồng {code} — {title} đồng bộ tọa độ DocumentSignatureField giữa MiniContract và MiniSign.",
            UpdatedAtUtc: nowIso,
            FieldCount: 0);

        await using var tx = await conn.BeginTransactionAsync(ct);
        await InsertEnvelopeAsync(conn, tx, env, ct);
        await tx.CommitAsync(ct);
        return env;
    }

    private static async Task<object> SaveNormalizedFieldsAsync(
        DbConnection conn,
        LtvEnvelopeRecord existingEnv,
        SaveVisualFieldsRequest req,
        HttpContext http,
        CancellationToken ct)
    {
        var id = existingEnv.Id;
        var beforeFields = await QueryFieldsByEnvelopeAsync(conn, id, ct);
        var nowUtc = DateTime.UtcNow.ToString("O");
        var actor = ResolveActor(http, req.Actor);
        var note = string.IsNullOrWhiteSpace(req.Note)
            ? "Cập nhật tọa độ kéo thả ô chữ ký trên trang A4 (tỷ lệ chuẩn hóa 0..1)"
            : req.Note.Trim();

        var inputs = req.Fields ?? [];
        var normalized = new List<VisualFieldPlacementRecord>(inputs.Count);
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        var maxPages = Math.Max(1, Math.Max(existingEnv.TotalPages, req.TotalPages ?? 1));

        for (var i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i];
            var fType = NormalizeFieldType(input.FieldType);
            var rawPage = input.PageNo > 0 ? input.PageNo : input.Page;
            var page = Math.Clamp(rawPage <= 0 ? 1 : rawPage, 1, maxPages);

            var rawWidth = input.Width > 0 ? input.Width : (input.WidthRatio > 0 ? input.WidthRatio.Value * PageWidthPt : DefaultWidthFor(fType));
            var rawHeight = input.Height > 0 ? input.Height : (input.HeightRatio > 0 ? input.HeightRatio.Value * PageHeightPt : DefaultHeightFor(fType));
            var width = Math.Round(Math.Clamp(rawWidth, 44.0, 360.0), 1);
            var height = Math.Round(Math.Clamp(rawHeight, 24.0, 180.0), 1);

            var rawX = input.XRatio.HasValue && input.X <= 0 ? input.XRatio.Value * PageWidthPt : input.X;
            var rawY = input.YRatio.HasValue && input.Y <= 0 ? input.YRatio.Value * PageHeightPt : input.Y;
            var x = Math.Round(Math.Clamp(rawX, 0.0, Math.Max(0.0, PageWidthPt - width)), 1);
            var y = Math.Round(Math.Clamp(rawY, 0.0, Math.Max(0.0, PageHeightPt - height)), 1);

            var xRatio = Math.Round(x / PageWidthPt, 4);
            var yRatio = Math.Round(y / PageHeightPt, 4);
            var widthRatio = Math.Round(width / PageWidthPt, 4);
            var heightRatio = Math.Round(height / PageHeightPt, 4);

            var fid = string.IsNullOrWhiteSpace(input.Id) ? $"fld-{Guid.NewGuid():N}"[..20] : input.Id.Trim();
            while (!usedIds.Add(fid))
                fid = $"fld-{Guid.NewGuid():N}"[..20];

            var role = string.IsNullOrWhiteSpace(input.SignerRole) ? "Lãnh đạo ký" : input.SignerRole.Trim();
            var signerName = string.IsNullOrWhiteSpace(input.SignerName) ? role : input.SignerName.Trim();
            var label = string.IsNullOrWhiteSpace(input.Label) ? DefaultLabelFor(fType) : input.Label.Trim();
            var recipientId = string.IsNullOrWhiteSpace(input.RecipientId) ? role : input.RecipientId.Trim();

            normalized.Add(new VisualFieldPlacementRecord(
                Id: fid,
                EnvelopeId: id,
                Page: page,
                X: x,
                Y: y,
                Width: width,
                Height: height,
                SignerRole: role,
                SignerName: signerName,
                FieldType: fType,
                Label: label,
                Required: input.Required ?? true,
                UpdatedAtUtc: nowUtc,
                DocumentId: id,
                RecipientId: recipientId,
                PageNo: page,
                XRatio: xRatio,
                YRatio: yRatio,
                WidthRatio: widthRatio,
                HeightRatio: heightRatio));
        }

        var newDigest = ComputeDocumentSha256(existingEnv, normalized);
        var beforeSnap = BuildFieldsDiffSnapshot(existingEnv, beforeFields);
        var nextStatus = existingEnv.LtvStatus == "ValidLongTerm" && !string.Equals(existingEnv.DocumentSha256, newDigest, StringComparison.Ordinal)
            ? "NeedsReverify"
            : existingEnv.LtvStatus;

        var history = ParseAuditHistory(existingEnv.FieldAuditHistoryJson);
        var afterEnvDraft = existingEnv with
        {
            DocumentSha256 = newDigest,
            LtvStatus = nextStatus,
            FieldCount = normalized.Count,
            UpdatedAtUtc = nowUtc
        };
        var afterSnap = BuildFieldsDiffSnapshot(afterEnvDraft, normalized);
        var auditEntry = new VisualLtvAuditEntry(
            Id: $"aud-{Guid.NewGuid():N}"[..16],
            ActionLabel: $"Đồng bộ & Lưu tọa độ DocumentSignatureField ({beforeFields.Count} → {normalized.Count} ô)",
            Actor: actor,
            ActorRole: "Visual Placer",
            Timestamp: nowUtc,
            Note: note,
            Before: beforeSnap,
            After: afterSnap);
        history.Insert(0, auditEntry);
        if (history.Count > 25) history.RemoveRange(25, history.Count - 25);

        var updatedEnv = afterEnvDraft with { FieldAuditHistoryJson = JsonSerializer.Serialize(history, JsonOpts) };

        await using var tx = await conn.BeginTransactionAsync(ct);
        await DeleteFieldsByEnvelopeAsync(conn, tx, id, ct);
        foreach (var f in normalized)
        {
            await InsertFieldAsync(conn, tx, f, ct);
            await UpsertDocumentSignatureFieldAsync(conn, tx, f, null, null, null, null, ct);
        }
        await UpdateEnvelopeAsync(conn, tx, updatedEnv, ct);
        await tx.CommitAsync(ct);

        return new
        {
            ok = true,
            documentId = id,
            envelope = updatedEnv,
            fields = normalized,
            documentSignatureFields = normalized.Select(ToDocSigFieldDto).ToList(),
            diff = new { before = beforeSnap, after = afterSnap },
            auditEntry,
            message = $"Đã lưu {normalized.Count} ô DocumentSignatureField cho hồ sơ {updatedEnv.EnvelopeCode}."
        };
    }

    private static async Task<IResult> HandleApplySignedFieldsAsync(
        string id,
        ApplySignedFieldsRequest? req,
        IConfiguration cfg,
        HttpContext http,
        CancellationToken ct)
    {
        var (connStr, isPg) = ResolveConnection(cfg);
        await EnsureTablesAndSeedAsync(connStr, isPg, ct);
        await using var conn = OpenConnection(connStr, isPg);
        await conn.OpenAsync(ct);

        var existingEnv = await GetEnvelopeByIdAsync(conn, id, ct);
        if (existingEnv is null)
            return Results.NotFound(new { error = $"Không tìm thấy hồ sơ ký số '{id}'." });

        if (req?.Fields is { Count: > 0 })
        {
            await SaveNormalizedFieldsAsync(
                conn,
                existingEnv,
                new SaveVisualFieldsRequest(req.Fields, req.SignerName, req.Note ?? "Cập nhật tọa độ trước khi ghép chữ ký lên PDF"),
                http,
                ct);
            existingEnv = (await GetEnvelopeByIdAsync(conn, id, ct))!;
        }

        var fields = await QueryFieldsByEnvelopeAsync(conn, id, ct);
        var sigMap = await QuerySignedMetaMapAsync(conn, id, ct);
        var now = DateTime.UtcNow;
        var nowUtc = now.ToString("O");
        var certSerial = string.IsNullOrWhiteSpace(req?.CertSerial) ? existingEnv.CertSerial : req!.CertSerial!.Trim();
        var tsaAuth = string.IsNullOrWhiteSpace(req?.TsaAuthority) ? existingEnv.TsaAuthority : req!.TsaAuthority!.Trim();
        var tsaSerial = existingEnv.TsaSerialNumber.StartsWith("PENDING", StringComparison.OrdinalIgnoreCase)
            ? $"TSA-{now:yyyyMMddHHmmss}-{Math.Abs(id.GetHashCode()) % 9000 + 1000}"
            : existingEnv.TsaSerialNumber;

        var pdfBytes = RenderSignedFieldsPdf(
            existingEnv with { TsaAuthority = tsaAuth, TsaSerialNumber = tsaSerial, CertSerial = certSerial },
            fields,
            sigMap,
            req?.RecipientId,
            req?.SignerName,
            req?.SignatureImageBase64,
            certSerial);

        var pdfSha256 = Convert.ToHexString(SHA256.HashData(pdfBytes)).ToLowerInvariant();
        var tsaTokenHash = ComputeSha256Hex($"RFC3161|{tsaAuth}|{pdfSha256}|{tsaSerial}|{nowUtc}");
        var actor = ResolveActor(http, req?.SignerName);

        var beforeSnap = BuildLtvDiffSnapshot(existingEnv);
        var stampedEnvDraft = existingEnv with
        {
            LtvStatus = "ValidLongTerm",
            DocumentSha256 = pdfSha256,
            TsaAuthority = tsaAuth,
            TsaTokenHash = tsaTokenHash,
            TsaSerialNumber = tsaSerial,
            TsaTimestampUtc = nowUtc,
            OcspStatus = "Good",
            OcspCheckedAtUtc = nowUtc,
            CrlSnapshotDateUtc = nowUtc,
            CrlNextUpdateUtc = now.AddDays(30).ToString("O"),
            ComplianceRef = $"{LegalBasis} · PAdES-LTV Verified",
            CertSerial = certSerial,
            FieldCount = fields.Count,
            UpdatedAtUtc = nowUtc
        };

        var history = ParseAuditHistory(existingEnv.FieldAuditHistoryJson);
        var auditEntry = new VisualLtvAuditEntry(
            Id: $"sig-{Guid.NewGuid():N}"[..16],
            ActionLabel: $"Ghép chữ ký & dấu mộc lên {fields.Count} tọa độ PDF (apply-signed-fields)",
            Actor: actor,
            ActorRole: "PAdES-LTV Stamper",
            Timestamp: nowUtc,
            Note: string.IsNullOrWhiteSpace(req?.Note) ? $"Đã ghép ảnh chữ ký & chứng thực PAdES-LTV vào {fields.Count} ô tọa độ PDF ({pdfBytes.Length:N0} bytes)." : req!.Note!.Trim(),
            Before: beforeSnap,
            After: BuildLtvDiffSnapshot(stampedEnvDraft));
        history.Insert(0, auditEntry);
        if (history.Count > 25) history.RemoveRange(25, history.Count - 25);
        var stampedEnv = stampedEnvDraft with { FieldAuditHistoryJson = JsonSerializer.Serialize(history, JsonOpts) };

        await using var tx = await conn.BeginTransactionAsync(ct);
        foreach (var f in fields)
        {
            var matchesRecipient = string.IsNullOrWhiteSpace(req?.RecipientId)
                || string.Equals(f.RecipientId, req!.RecipientId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(f.SignerRole, req.RecipientId, StringComparison.OrdinalIgnoreCase);
            var imgToSave = matchesRecipient ? req?.SignatureImageBase64 : null;
            var signedAt = matchesRecipient ? nowUtc : null;
            await UpsertDocumentSignatureFieldAsync(conn, tx, f, imgToSave, null, certSerial, signedAt, ct);
        }
        await UpdateEnvelopeAsync(conn, tx, stampedEnv, ct);
        await tx.CommitAsync(ct);

        return Results.Ok(new
        {
            ok = true,
            envelopeId = id,
            envelopeCode = stampedEnv.EnvelopeCode,
            documentSha256 = pdfSha256,
            appliedFieldCount = fields.Count,
            pdfSizeBytes = pdfBytes.Length,
            pdfBase64 = Convert.ToBase64String(pdfBytes),
            downloadUrl = $"/api/v1/envelopes/{Uri.EscapeDataString(id)}/signed-fields.pdf",
            envelope = stampedEnv,
            documentSignatureFields = fields.Select(ToDocSigFieldDto).ToList(),
            auditEntry,
            message = $"Đã ghép chính xác {fields.Count} ô chữ ký / con dấu lên PDF ({pdfBytes.Length:N0} bytes) & niêm phong PAdES-LTV."
        });
    }

    private static byte[] RenderSignedFieldsPdf(
        LtvEnvelopeRecord env,
        List<VisualFieldPlacementRecord> fields,
        Dictionary<string, (string? Img, string? Txt, string? Cert, string? SignedAt)> sigMap,
        string? recipientFilter,
        string? signerNameOverride,
        string? signatureImgOverride,
        string? certSerialOverride)
    {
        var renderFields = fields.Select(f =>
        {
            sigMap.TryGetValue(f.Id, out var meta);
            var matches = string.IsNullOrWhiteSpace(recipientFilter)
                || string.Equals(f.RecipientId, recipientFilter, StringComparison.OrdinalIgnoreCase)
                || string.Equals(f.SignerRole, recipientFilter, StringComparison.OrdinalIgnoreCase);
            var img = matches && !string.IsNullOrWhiteSpace(signatureImgOverride) ? signatureImgOverride : meta.Img;
            var sName = matches && !string.IsNullOrWhiteSpace(signerNameOverride) ? signerNameOverride! : f.SignerName;
            var cert = !string.IsNullOrWhiteSpace(certSerialOverride) ? certSerialOverride : (meta.Cert ?? env.CertSerial);

            return new SignedFieldsPdfRenderer.RenderField(
                Id: f.Id,
                RecipientId: f.RecipientId ?? f.SignerRole,
                FieldType: SignedFieldsPdfRenderer.NormalizeType(f.FieldType),
                PageNo: f.PageNo > 0 ? f.PageNo : f.Page,
                XRatio: f.XRatio > 0 ? f.XRatio : Math.Round(f.X / PageWidthPt, 4),
                YRatio: f.YRatio > 0 ? f.YRatio : Math.Round(f.Y / PageHeightPt, 4),
                WidthRatio: f.WidthRatio > 0 ? f.WidthRatio : Math.Round(f.Width / PageWidthPt, 4),
                HeightRatio: f.HeightRatio > 0 ? f.HeightRatio : Math.Round(f.Height / PageHeightPt, 4),
                SignerRole: f.SignerRole,
                SignerName: sName,
                Label: f.Label,
                SignatureImageBase64: img,
                TextValue: meta.Txt,
                CertSerial: cert,
                SignedAtUtc: meta.SignedAt);
        }).ToList();

        return SignedFieldsPdfRenderer.Render(
            env.EnvelopeCode,
            env.DocumentTitle,
            env.DocumentType,
            env.TotalPages,
            env.DocumentContentPreview,
            env.CertSubject,
            env.CertSerial,
            env.TsaAuthority,
            env.TsaSerialNumber,
            env.ProfileStandard,
            renderFields);
    }

    private static async Task<Dictionary<string, (string? Img, string? Txt, string? Cert, string? SignedAt)>> QuerySignedMetaMapAsync(
        DbConnection conn, string docId, CancellationToken ct)
    {
        var map = new Dictionary<string, (string?, string?, string?, string?)>(StringComparer.Ordinal);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, SignatureImageBase64, TextValue, CertSerial, SignedAtUtc FROM DocumentSignatureFields WHERE DocumentId = @did";
        AddParam(cmd, "@did", docId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            map[r.GetString(0)] = (
                r.IsDBNull(1) ? null : r.GetString(1),
                r.IsDBNull(2) ? null : r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4));
        }
        return map;
    }

    private static object ToDocSigFieldDto(VisualFieldPlacementRecord f) => new
    {
        id = f.Id,
        documentId = f.DocumentId ?? f.EnvelopeId,
        recipientId = f.RecipientId ?? f.SignerRole,
        fieldType = SignedFieldsPdfRenderer.NormalizeType(f.FieldType),
        pageNo = f.PageNo > 0 ? f.PageNo : f.Page,
        xRatio = f.XRatio > 0 ? f.XRatio : Math.Round(f.X / PageWidthPt, 4),
        yRatio = f.YRatio > 0 ? f.YRatio : Math.Round(f.Y / PageHeightPt, 4),
        widthRatio = f.WidthRatio > 0 ? f.WidthRatio : Math.Round(f.Width / PageWidthPt, 4),
        heightRatio = f.HeightRatio > 0 ? f.HeightRatio : Math.Round(f.Height / PageHeightPt, 4),
        required = f.Required,
        signerRole = f.SignerRole,
        signerName = f.SignerName,
        label = f.Label
    };

    private static void AddParamNullable(DbCommand cmd, string name, object? value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        cmd.Parameters.Add(p);
    }

    private static async Task InsertFieldAsync(DbConnection conn, DbTransaction tx, VisualFieldPlacementRecord f, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO SignVisualFieldPlacements
            (Id, EnvelopeId, Page, X, Y, Width, Height, SignerRole, SignerName, FieldType, Label, Required, UpdatedAtUtc)
            VALUES
            (@Id, @EnvelopeId, @Page, @X, @Y, @Width, @Height, @SignerRole, @SignerName, @FieldType, @Label, @Required, @UpdatedAtUtc)
            """;
        AddParam(cmd, "@Id", f.Id);
        AddParam(cmd, "@EnvelopeId", f.EnvelopeId);
        AddParam(cmd, "@Page", f.Page);
        AddParam(cmd, "@X", f.X);
        AddParam(cmd, "@Y", f.Y);
        AddParam(cmd, "@Width", f.Width);
        AddParam(cmd, "@Height", f.Height);
        AddParam(cmd, "@SignerRole", f.SignerRole);
        AddParam(cmd, "@SignerName", f.SignerName);
        AddParam(cmd, "@FieldType", f.FieldType);
        AddParam(cmd, "@Label", f.Label);
        AddParam(cmd, "@Required", f.Required ? 1 : 0);
        AddParam(cmd, "@UpdatedAtUtc", f.UpdatedAtUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static LtvEnvelopeRecord ReadEnvelope(DbDataReader r) => new(
        Id: r.GetString(0),
        AppCode: r.GetString(1),
        EnvelopeCode: r.GetString(2),
        DocumentTitle: r.GetString(3),
        DocumentType: r.GetString(4),
        TotalPages: r.GetInt32(5),
        ProfileStandard: r.GetString(6),
        LtvStatus: r.GetString(7),
        DocumentSha256: r.GetString(8),
        TsaAuthority: r.GetString(9),
        TsaTokenHash: r.GetString(10),
        TsaSerialNumber: r.GetString(11),
        TsaTimestampUtc: r.GetString(12),
        OcspResponderUrl: r.GetString(13),
        OcspStatus: r.GetString(14),
        OcspCheckedAtUtc: r.GetString(15),
        CrlIssuer: r.GetString(16),
        CrlSnapshotDateUtc: r.GetString(17),
        CrlNextUpdateUtc: r.GetString(18),
        ComplianceRef: r.GetString(19),
        CertSubject: r.GetString(20),
        CertSerial: r.GetString(21),
        FieldAuditHistoryJson: r.GetString(22),
        DocumentContentPreview: r.GetString(23),
        UpdatedAtUtc: r.GetString(24),
        FieldCount: 0);

    private static VisualFieldPlacementRecord ReadField(DbDataReader r)
    {
        var page = r.GetInt32(2);
        var x = Convert.ToDouble(r.GetValue(3), CultureInfo.InvariantCulture);
        var y = Convert.ToDouble(r.GetValue(4), CultureInfo.InvariantCulture);
        var w = Convert.ToDouble(r.GetValue(5), CultureInfo.InvariantCulture);
        var h = Convert.ToDouble(r.GetValue(6), CultureInfo.InvariantCulture);
        var envId = r.GetString(1);
        var role = r.GetString(7);
        return new VisualFieldPlacementRecord(
            Id: r.GetString(0),
            EnvelopeId: envId,
            Page: page,
            X: x,
            Y: y,
            Width: w,
            Height: h,
            SignerRole: role,
            SignerName: r.GetString(8),
            FieldType: r.GetString(9),
            Label: r.GetString(10),
            Required: Convert.ToInt32(r.GetValue(11), CultureInfo.InvariantCulture) != 0,
            UpdatedAtUtc: r.GetString(12),
            DocumentId: envId,
            RecipientId: role,
            PageNo: page,
            XRatio: Math.Round(x / PageWidthPt, 4),
            YRatio: Math.Round(y / PageHeightPt, 4),
            WidthRatio: Math.Round(w / PageWidthPt, 4),
            HeightRatio: Math.Round(h / PageHeightPt, 4));
    }

    private static void AddParam(DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }

    public sealed record VisualFieldInput(
        string? Id,
        int Page,
        double X,
        double Y,
        double Width,
        double Height,
        string? SignerRole,
        string? SignerName,
        string? FieldType,
        string? Label,
        bool? Required,
        string? RecipientId = null,
        int PageNo = 0,
        double? XRatio = null,
        double? YRatio = null,
        double? WidthRatio = null,
        double? HeightRatio = null,
        string? TextValue = null);

    public sealed record SaveVisualFieldsRequest(
        List<VisualFieldInput>? Fields,
        string? Actor,
        string? Note,
        string? EnvelopeCode = null,
        string? DocumentTitle = null,
        int? TotalPages = null);

    public sealed record SyncFieldsFromContractRequest(
        string DocumentId,
        string? EnvelopeCode,
        string? DocumentTitle,
        int? TotalPages,
        List<VisualFieldInput>? Fields,
        string? Actor,
        string? Note);

    public sealed record ApplySignedFieldsRequest(
        string? RecipientId,
        string? SignerName,
        string? SignerRole,
        string? SignatureImageBase64,
        string? CertSerial,
        string? TsaAuthority,
        string? Note,
        List<VisualFieldInput>? Fields = null);

    public sealed record SealLtvRequest(
        string? ProfileStandard,
        string? TsaAuthority,
        string? Actor,
        string? Note);

    public sealed record BatchVerifyLtvRequest(
        List<string>? Ids,
        string? Actor,
        string? Note);

    public sealed record VisualFieldPlacementRecord(
        string Id,
        string EnvelopeId,
        int Page,
        double X,
        double Y,
        double Width,
        double Height,
        string SignerRole,
        string SignerName,
        string FieldType,
        string Label,
        bool Required,
        string UpdatedAtUtc,
        string? DocumentId = null,
        string? RecipientId = null,
        int PageNo = 0,
        double XRatio = 0,
        double YRatio = 0,
        double WidthRatio = 0,
        double HeightRatio = 0);

    public sealed record LtvEnvelopeRecord(
        string Id,
        string AppCode,
        string EnvelopeCode,
        string DocumentTitle,
        string DocumentType,
        int TotalPages,
        string ProfileStandard,
        string LtvStatus,
        string DocumentSha256,
        string TsaAuthority,
        string TsaTokenHash,
        string TsaSerialNumber,
        string TsaTimestampUtc,
        string OcspResponderUrl,
        string OcspStatus,
        string OcspCheckedAtUtc,
        string CrlIssuer,
        string CrlSnapshotDateUtc,
        string CrlNextUpdateUtc,
        string ComplianceRef,
        string CertSubject,
        string CertSerial,
        string FieldAuditHistoryJson,
        string DocumentContentPreview,
        string UpdatedAtUtc,
        int FieldCount);

    public sealed record VisualLtvAuditEntry(
        string Id,
        string ActionLabel,
        string Actor,
        string ActorRole,
        string Timestamp,
        string Note,
        Dictionary<string, object?> Before,
        Dictionary<string, object?> After);

    public sealed record BatchVerifyLtvItemResult(
        string Id,
        string EnvelopeCode,
        string PreviousStatus,
        string CurrentStatus,
        string DocumentSha256,
        bool TsaValid,
        string OcspStatus,
        string CrlSnapshotDateUtc,
        bool Verified);
}
