using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace NexusMods.App.UI.Workbench;

internal sealed class ReviewProtocolException : IOException
{
    public ReviewProtocolException() : base("Incompatible nma2-engine protocol") { }
    public ReviewProtocolException(string message) : base(message) { }
    public ReviewProtocolException(string message, int hresult) : base(message, hresult) { }
    public ReviewProtocolException(string message, Exception innerException) : base(message, innerException) { }
}
