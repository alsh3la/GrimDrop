namespace Drop;

/// Word, Excel and PowerPoint files to PDF, by the Office on this PC: nothing else shows them exactly as they are.
public static class ConvertOffice
{
    private enum App { Word, Excel, PowerPoint }

    private static App For(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".xls" or ".xlsx" or ".xlsm" or ".ods" => App.Excel,
        ".ppt" or ".pptx" or ".ppsx" or ".odp" => App.PowerPoint,
        _ => App.Word,
    };

    private const int NoMacros = 3;                          // msoAutomationSecurityForceDisable
    private const string NotThePassword = "Grim has no password";       // so a locked file fails instead of asking in a window nobody sees

    public static void ToPdf(string path, string pdf)
    {
        var app = For(path);
        var type = Type.GetTypeFromProgID($"{app}.Application") ?? throw new InvalidDataException($"This needs Microsoft {app} on this PC.");
        dynamic office = Activator.CreateInstance(type)!;
        dynamic? file = null;
        // PowerPoint is one program for everybody: the one the user has open must stay open.
        var mine = true;
        try
        {
            office.AutomationSecurity = NoMacros;
            switch (app)
            {
                case App.Word:
                    office.DisplayAlerts = 0;
                    file = office.Documents.Open(FileName: path, ConfirmConversions: false, ReadOnly: true, AddToRecentFiles: false, PasswordDocument: NotThePassword);
                    file.ExportAsFixedFormat(pdf, 17);
                    break;
                case App.Excel:
                    office.DisplayAlerts = false;
                    file = office.Workbooks.Open(Filename: path, UpdateLinks: 0, ReadOnly: true, Password: NotThePassword);
                    file.ExportAsFixedFormat(0, pdf);
                    break;
                case App.PowerPoint:
                    mine = (int)office.Presentations.Count == 0;
                    file = office.Presentations.Open(path, -1, 0, 0);          // read only, no window
                    file.SaveAs(pdf, 32);
                    break;
            }
        }
        finally
        {
            try { if (app == App.PowerPoint) file?.Close(); else file?.Close(false); } catch (Exception ex) { Log.Quiet(ex); }
            try { if (mine) office.Quit(); } catch (Exception ex) { Log.Quiet(ex); }
        }
    }
}
