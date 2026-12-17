using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MiniSign.Services;

namespace MiniSign.Controllers;

[Authorize]
[ApiController]
[Route("api/v1/signgate")]
[Produces("application/json")]
public sealed class SignGateController(ISignGateAndUsbTokenService svc) : ControllerBase
{
    [HttpGet("overview")]
    [HttpGet("/SignGate/Overview")]
    public async Task<IActionResult> Overview(CancellationToken ct)
        => Ok(await svc.GetOverviewAsync(ct));

    [HttpGet("channels")]
    public async Task<IActionResult> ListChannels(CancellationToken ct = default)
        => Ok(await svc.GetSignGateChannelsAsync(ct));

    [HttpPost("verify-batch")]
    public async Task<IActionResult> VerifyBatch([FromBody] SignGateVerifyBatchRequestDto dto, CancellationToken ct = default)
        => Ok(await svc.VerifyBatchAsync(dto, ct));

    [HttpGet("tsa-timestamp")]
    public async Task<IActionResult> ListTsaTimestampLog([FromQuery] string? q = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 15, CancellationToken ct = default)
        => Ok(await svc.ListTsaStampsAsync(q, page, pageSize, ct));

    [HttpPost("tsa-timestamp")]
    public async Task<IActionResult> IssueTsaTimestamp([FromBody] SignGateTsaRequestDto dto, CancellationToken ct = default)
    {
        var (ok, msg, stamp) = await svc.CreateTsaStampAsync(dto, ct);
        return ok ? Ok(new { ok, msg, stamp }) : BadRequest(new { ok = false, error = msg });
    }

    [HttpGet("/api/v1/network-gen/provisions")]
    public async Task<IActionResult> ListNetworkProvisions(CancellationToken ct = default)
        => Ok(await svc.ListProvisionedNetworksAsync(ct));

    [HttpPost("/api/v1/network-gen/provision")]
    public async Task<IActionResult> ProvisionTenantNetwork([FromBody] NetworkGenProvisionDto dto, CancellationToken ct = default)
    {
        var (ok, msg, provisioned) = await svc.ProvisionTenantNetworkAsync(dto, ct);
        return ok ? Ok(new { ok, msg, provisioned }) : BadRequest(new { ok = false, error = msg });
    }

    [HttpGet("vaults")]
    public async Task<IActionResult> ListVaults([FromQuery] string? q = null, [FromQuery] string? mode = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 15, CancellationToken ct = default)
        => Ok(await svc.ListVaultsAsync(q, mode, page, pageSize, ct));

    [HttpPost("vaults")]
    public async Task<IActionResult> UpsertVault([FromBody] SignGateVaultUpsertDto dto, CancellationToken ct)
    {
        var (ok, msg, vault) = await svc.UpsertVaultAsync(dto, ct);
        return ok ? Ok(new { ok, msg, vault }) : BadRequest(new { ok = false, error = msg });
    }

    [HttpDelete("vaults/{id:int}")]
    public async Task<IActionResult> DeleteVault(int id, CancellationToken ct)
    {
        var (ok, msg) = await svc.DeleteVaultAsync(id, ct);
        return ok ? Ok(new { ok, msg }) : NotFound(new { ok = false, error = msg });
    }

    [HttpGet("requests")]
    public async Task<IActionResult> ListRequests([FromQuery] string? q = null, [FromQuery] string? channel = null, [FromQuery] string? status = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 15, CancellationToken ct = default)
        => Ok(await svc.ListRequestsAsync(q, channel, status, page, pageSize, ct));

    [HttpPost("requests")]
    public async Task<IActionResult> CreateRequest([FromBody] SignGateCreateRequestDto dto, CancellationToken ct)
    {
        var (ok, msg, req) = await svc.CreateRequestAsync(dto, ct);
        return ok ? Ok(new { ok, msg, request = req }) : BadRequest(new { ok = false, error = msg });
    }

    [HttpPost("requests/{id:int}/sign")]
    public async Task<IActionResult> SignRequest(int id, [FromBody] SignGateSignActionDto? dto = null, CancellationToken ct = default)
    {
        var (ok, msg, req) = await svc.SignRequestAsync(id, dto, ct);
        return ok ? Ok(new { ok, msg, request = req }) : BadRequest(new { ok = false, error = msg });
    }

    [HttpPost("remote-hash-sign")]
    [HttpPost("/SignGate/RemoteHashSign")]
    public async Task<IActionResult> RemoteHashSign([FromBody] SignGateRemoteHashSignDto dto, CancellationToken ct)
    {
        var (ok, msg, result) = await svc.RemoteHashSignAsync(dto, ct);
        return ok ? Ok(new { ok, msg, result }) : BadRequest(new { ok = false, error = msg });
    }

    [HttpGet("tsa/stamps")]
    public async Task<IActionResult> ListTsaStamps([FromQuery] string? q = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 15, CancellationToken ct = default)
        => Ok(await svc.ListTsaStampsAsync(q, page, pageSize, ct));

    [HttpPost("tsa/stamp")]
    public async Task<IActionResult> CreateTsaStamp([FromBody] SignGateTsaRequestDto dto, CancellationToken ct)
    {
        var (ok, msg, stamp) = await svc.CreateTsaStampAsync(dto, ct);
        return ok ? Ok(new { ok, msg, stamp }) : BadRequest(new { ok = false, error = msg });
    }

    [HttpGet("crl-ocsp/checks")]
    public async Task<IActionResult> ListCrlOcspChecks([FromQuery] string? q = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 15, CancellationToken ct = default)
        => Ok(await svc.ListCrlOcspChecksAsync(q, page, pageSize, ct));

    [HttpPost("crl-ocsp/verify")]
    [HttpPost("/SignGate/VerifyCertificate")]
    public async Task<IActionResult> VerifyCrlOcsp([FromBody] SignGateCrlOcspRequestDto dto, CancellationToken ct)
    {
        var (ok, msg, check) = await svc.VerifyCrlOcspAsync(dto, ct);
        return ok ? Ok(new { ok, msg, check }) : BadRequest(new { ok = false, error = msg });
    }

    [HttpGet("audit-ledger")]
    public async Task<IActionResult> AuditLedger([FromQuery] string? q = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 15, CancellationToken ct = default)
        => Ok(await svc.GetAuditLedgerAsync(q, page, pageSize, ct));

    [HttpGet("webhooks")]
    public async Task<IActionResult> ListWebhooks([FromQuery] string? q = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 15, CancellationToken ct = default)
        => Ok(await svc.ListWebhooksAsync(q, page, pageSize, ct));

    [HttpPost("webhooks")]
    public async Task<IActionResult> CreateWebhook([FromBody] SignGateWebhookCreateDto dto, CancellationToken ct)
    {
        var (ok, msg, webhook) = await svc.CreateWebhookAsync(dto, ct);
        return ok ? Ok(new { ok, msg, webhook }) : BadRequest(new { ok = false, error = msg });
    }

    [HttpPost("webhooks/{id:int}/dispatch")]
    public async Task<IActionResult> DispatchWebhook(int id, CancellationToken ct)
    {
        var (ok, msg, webhook) = await svc.DispatchWebhookAsync(id, ct);
        return ok ? Ok(new { ok, msg, webhook }) : NotFound(new { ok = false, error = msg });
    }
}
