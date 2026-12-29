using System.Text.Json;
namespace Scout.Core;

public sealed partial class PdfPageTextStore
{
    public string ContinuationCursor()
    {using var db=Open();using var c=db.CreateCommand();c.CommandText="SELECT path FROM pdf_text_continuation WHERE id=1";return c.ExecuteScalar() as string??"";}
    public void ContinuationCursor(string path)
    {using var db=Open();using var c=db.CreateCommand();c.CommandText="INSERT INTO pdf_text_continuation VALUES(1,$path) ON CONFLICT(id) DO UPDATE SET path=excluded.path";c.Parameters.AddWithValue("$path",path);c.ExecuteNonQuery();}
}
