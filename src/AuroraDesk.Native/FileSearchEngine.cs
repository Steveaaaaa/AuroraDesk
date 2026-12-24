using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace AuroraDesk.Native;

public sealed record FileSearchHit(string FileName, string FullPath, bool IsFolder, string Engine);

/// <summary>
/// Optional fallback query against Windows native Search Index (OLE DB Provider=Search.CollatorDSO).
/// Zero external apps required (does not depend on or talk to Everything).
/// </summary>
public static class FileSearchEngine
{
    public static Task<List<FileSearchHit>> SearchAsync(string query, int maxResults, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Trim().Length < 2)
            return Task.FromResult(new List<FileSearchHit>());

        return Task.Run(() =>
        {
            if (ct.IsCancellationRequested) return new List<FileSearchHit>();
            return QueryWindowsSearchIndex(query, maxResults, ct);
        }, ct);
    }

    private static List<FileSearchHit> QueryWindowsSearchIndex(string query, int maxResults, CancellationToken ct)
    {
        var results = new List<FileSearchHit>();
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0) return results;

        var whereClauses = new List<string>();
        foreach (string rawTerm in terms)
        {
            // Skip advanced operators handled by AuroraDesk's built-in DiskFileIndexService
            if (rawTerm.StartsWith('!') || rawTerm.Contains('|') || rawTerm.Contains(':')) continue;
            string term = rawTerm.Trim('*');
            if (string.IsNullOrEmpty(term)) continue;
            string escaped = EscapeSqlLike(term);
            if (term.Length >= 2 && term[0] == '.' && term.Skip(1).All(char.IsLetterOrDigit))
            {
                string extEsc = term.Replace("'", "''");
                whereClauses.Add($"(System.FileExtension = '{extEsc}' OR System.ItemName LIKE '%{escaped}%')");
            }
            else
            {
                whereClauses.Add($"System.ItemName LIKE '%{escaped}%'");
            }
        }
        if (whereClauses.Count == 0) return results;

        string sql = $"SELECT TOP {Math.Clamp(maxResults, 1, 30)} System.ItemName, System.ItemPathDisplay, System.ItemType " +
                     $"FROM SystemIndex WHERE {string.Join(" AND ", whereClauses)} " +
                     "ORDER BY System.DateModified DESC";

        object? conn = null;
        object? rs = null;
        try
        {
            var connType = Type.GetTypeFromProgID("ADODB.Connection");
            var rsType = Type.GetTypeFromProgID("ADODB.Recordset");
            if (connType == null || rsType == null) return results;

            conn = Activator.CreateInstance(connType);
            rs = Activator.CreateInstance(rsType);
            if (conn == null || rs == null) return results;

            dynamic dConn = conn;
            dynamic dRs = rs;
            dConn.ConnectionTimeout = 2;
            dConn.CommandTimeout = 2;
            dConn.Open("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");

            if (ct.IsCancellationRequested) return results;
            dRs.Open(sql, dConn);

            while (!dRs.EOF && results.Count < maxResults && !ct.IsCancellationRequested)
            {
                string? name = dRs.Fields["System.ItemName"]?.Value as string;
                string? path = dRs.Fields["System.ItemPathDisplay"]?.Value as string;
                string? itemType = dRs.Fields["System.ItemType"]?.Value as string;

                if (!string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(name))
                {
                    bool isFolder = string.Equals(itemType, "Directory", StringComparison.OrdinalIgnoreCase);
                    results.Add(new FileSearchHit(name, path, isFolder, "系统索引"));
                }
                dRs.MoveNext();
            }
        }
        catch { }
        finally
        {
            try { if (rs != null) ((dynamic)rs).Close(); } catch { }
            try { if (conn != null) ((dynamic)conn).Close(); } catch { }
            if (rs != null && Marshal.IsComObject(rs)) try { Marshal.ReleaseComObject(rs); } catch { }
            if (conn != null && Marshal.IsComObject(conn)) try { Marshal.ReleaseComObject(conn); } catch { }
        }

        return results;
    }

    private static string EscapeSqlLike(string input) =>
        input.Replace("'", "''")
             .Replace("[", "[[]")
             .Replace("%", "[%]")
             .Replace("_", "[_]");
}
