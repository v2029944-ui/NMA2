namespace NexusMods.Abstractions.NexusWebApi.Types;

/// <summary>
/// specialized variant of NXMUrl for oauth callback links
/// </summary>
// ReSharper disable once IdentifierTypo
// ReSharper disable once InconsistentNaming
public class NXMOAuthUrl : NXMUrl
{
    /// <summary>
    /// a code. This gets used in another request to get at the actual authorization code
    /// </summary>
    public string? Code => Query.GetValues("code") is [var code] && Query["error"] == null ? code : null;

    /// <summary>
    /// this is a random id we generated when initially creating the request, it allows us to
    /// match the respons to the initial request we made
    /// </summary>
    public string? State => Query.GetValues("state") is [var state] ? state : null;

    /// <summary>
    /// constructor
    /// </summary>
    /// <param name="uri">parsed url</param>
    public NXMOAuthUrl(Uri uri)
    {
        UrlType = NXMUrlType.OAuth;
        if (uri.Scheme != "nxm" || uri.Host != "oauth" || uri.AbsolutePath != "/callback" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("Invalid NXM URL");
    }

    /// <summary>
    /// serialize the url
    /// </summary>
    public override string ToString() => $"nxm://oauth/callback?{QueryString}";
}
