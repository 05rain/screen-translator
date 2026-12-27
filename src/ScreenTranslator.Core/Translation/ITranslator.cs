using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenTranslator.Core.Translation
{
    public interface ITranslator
    {
        /// <summary>Stable id used as part of the translation cache key.</summary>
        string Id { get; }

        /// <summary>Translates every text; the result has the same length and order as the input.</summary>
        Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string from, string to, CancellationToken cancellationToken);
    }

    public sealed class TranslationException : System.Exception
    {
        public TranslationException(string message, System.Exception inner = null) : base(message, inner) { }
    }
}
