using System.Text;

namespace cMdViewer.Core.Documents;

/// <summary>What a save wrote: the encoding it used, which is not the file's old one when that could not hold the text.</summary>
public sealed record DocumentSaveResult(Encoding Encoding, string EncodingName, long SizeInBytes);
