using System.Text;

namespace MDBNavigator.Workbench.Application.CsvImport
{
    public static class CsvText
    {
        // A reader that throws DecoderFallbackException on bytes that aren't UTF-8, instead of quietly turning them into
        // U+FFFD, which would write damaged text into the user's table. UTF-8 only: a UTF-16 file starts with 0xFF 0xFE
        // or 0xFE 0xFF, which are invalid UTF-8, so it gets the "not UTF-8" message. (UTF-16 is left out on purpose: the
        // browser cuts the sample after a 0x0A byte, which is only safe in UTF-8.)
        // A byte order mark stays in the text as U+FEFF: CsvRecordReader and the preview drop it, so Excel's "CSV UTF-8"
        // files work.
        public static StreamReader OpenReader(Stream stream)
            => new(stream, new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: false,
                bufferSize: 64 * 1024, leaveOpen: true);

        internal const char ByteOrderMark = (char)0xFEFF;
    }
}
