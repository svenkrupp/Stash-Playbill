using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StashPlaybill.Core;
using StashPlaybill.Providers;

namespace StashPlaybill.Api;

/// <summary>The pictures shown while picking. No login, because an img tag can't send one: the signed address is the proof.</summary>
[ApiController]
[Route("StashPlaybill")]
[AllowAnonymous]
public sealed class PictureController(PickBook book) : ControllerBase
{
    [HttpGet("Picture/{ticket}")]
    public async Task<ActionResult> Picture(string ticket, CancellationToken ct)
    {
        try
        {
            if (await book.ReadAsync(ticket, true, ct).ConfigureAwait(false) is not { } image)
            {
                return NotFound();
            }

            // an svg opened on its own must not be able to run anything
            Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; sandbox";
            Response.Headers.XContentTypeOptions = "nosniff";
            Response.Headers.CacheControl = "private, max-age=3600";
            return File(image.Bytes, image.Mime);
        }
        catch (StashException)
        {
            return NotFound();
        }
    }
}
