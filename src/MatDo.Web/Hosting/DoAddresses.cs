namespace MatDo.Hosting;

/// <summary>
/// Where the host maps MatDo's endpoints (the defaults are the standalone MatDo's). The pages' scripts read the address of the browser API from the shell
/// (<c>data-matdo-api</c>), the pages show the webhook's address from here, and the endpoints are mapped under these prefixes.
/// </summary>
public sealed class DoAddresses
{
    /// <summary>The API of MatDo's own pages (cookie, anti-forgery): <c>/api/app</c>.</summary>
    public string BrowserApi { get; set; } = "/api/app";

    /// <summary>The API for apps (ThixDo desktop and iOS, docs/APP-API.md): <c>/api/apps/v1</c>; MatCloud: <c>/api/v1/do</c>.</summary>
    public string AppApi { get; set; } = "/api/apps/v1";

    /// <summary>The webhook, followed by its token: <c>/api/v1/webhook</c>.</summary>
    public string Webhook { get; set; } = "/api/v1/webhook";
}
