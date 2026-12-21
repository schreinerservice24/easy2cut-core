using System.Collections.Generic;

namespace easy2cut.Contours
{
    /// <summary>Result of reading: the contour (null on errors) and the error messages.</summary>
    public sealed class ContourReadResult
    {
        public PartContour Contour { get; set; }
        public List<string> Errors { get; } = new List<string>();
    }

    /// <summary>Reads exactly one part from a file of a specific format. One reader per format; quantity, material and grain are set by the caller.</summary>
    public interface IContourReader
    {
        /// <summary>File extension of the format, lower case and without dot.</summary>
        string Extension { get; }

        ContourReadResult Read(byte[] data);
    }
}
