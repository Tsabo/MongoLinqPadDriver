using System.Windows;
using System.Windows.Media;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MongoLinqPadDriver;

public partial class MongoConnectionDialog
{
    private readonly ConnectionProperties _props;

    public MongoConnectionDialog(ConnectionProperties props)
    {
        _props = props;
        InitializeComponent();
        LoadFromProps();
    }

    private void LoadFromProps()
    {
        TxtConnectionString.Text = _props.ConnectionString;
        if (_props.DatabaseMode == DatabaseSelectionMode.AllDatabases)
            RbAllDatabases.IsChecked = true;
        else
            RbSpecificDatabase.IsChecked = true;

        CmbDatabaseName.Text = _props.DatabaseName;
        SldrSampleSize.Value = _props.SampleSize;
        ChkInferNested.IsChecked = _props.InferNestedTypes;
        TxtExcluded.Text = _props.ExcludedCollections;
        TxtSchemaOverridesPath.Text = _props.SchemaOverridesPath;
        SldrCacheTtl.Value = _props.CacheTtlHours;
        ChkIsProduction.IsChecked = _props.IsProduction;
        UpdateSampleSizeLabel(_props.SampleSize);
        UpdateCacheTtlLabel(_props.CacheTtlHours);
        UpdateDatabaseControls();
    }

    private void SaveToProps()
    {
        _props.ConnectionString = TxtConnectionString.Text.Trim();
        _props.DatabaseMode = RbAllDatabases.IsChecked == true
            ? DatabaseSelectionMode.AllDatabases
            : DatabaseSelectionMode.SpecificDatabase;

        _props.DatabaseName = CmbDatabaseName.Text.Trim();
        _props.SampleSize = (int)SldrSampleSize.Value;
        _props.InferNestedTypes = ChkInferNested.IsChecked == true;
        _props.ExcludedCollections = TxtExcluded.Text.Trim();
        _props.SchemaOverridesPath = TxtSchemaOverridesPath.Text.Trim();
        _props.CacheTtlHours = (int)SldrCacheTtl.Value;
        _props.IsProduction = ChkIsProduction.IsChecked == true;
    }

    private void DatabaseMode_Changed(object sender, RoutedEventArgs e)
        => UpdateDatabaseControls();

    private void UpdateDatabaseControls()
    {
        if (CmbDatabaseName is null)
            return;

        CmbDatabaseName.IsEnabled = RbSpecificDatabase?.IsChecked == true;
    }

    private async void CmbDatabaseName_DropDownOpened(object sender, EventArgs e)
    {
        var cs = TxtConnectionString.Text.Trim();
        if (string.IsNullOrWhiteSpace(cs))
            return;

        try
        {
            var currentText = CmbDatabaseName.Text;
            var databases = await Task.Run(() =>
            {
                var settings = MongoClientSettings.FromConnectionString(cs);
                settings.ServerSelectionTimeout = TimeSpan.FromSeconds(5);
                settings.ConnectTimeout = TimeSpan.FromSeconds(5);
                var client = new MongoClient(settings);
                return client.ListDatabaseNames().ToList();
            });

            CmbDatabaseName.ItemsSource = databases.OrderBy(d => d).ToList();
            CmbDatabaseName.Text = currentText;
        }
        catch
        {
            // Silently fail — user can still type a name manually
        }
    }

    private void SldrSampleSize_ValueChanged(object sender,
        RoutedPropertyChangedEventArgs<double> e)
        => UpdateSampleSizeLabel((int)e.NewValue);

    private void UpdateSampleSizeLabel(int v)
    {
        if (TxtSampleSizeValue is null)
            return;

        TxtSampleSizeValue.Text = v.ToString();
    }

    private void SldrCacheTtl_ValueChanged(object sender,
        RoutedPropertyChangedEventArgs<double> e)
        => UpdateCacheTtlLabel((int)e.NewValue);

    private void UpdateCacheTtlLabel(int v)
    {
        if (TxtCacheTtlValue is null)
            return;

        TxtCacheTtlValue.Text = v == 0
            ? "off"
            : v.ToString();
    }

    private async void BtnTest_Click(object sender, RoutedEventArgs e)
    {
        TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0xAA));
        TxtStatus.Text = "Connecting…";
        BtnTest.IsEnabled = false;
        BtnOk.IsEnabled = false;

        var cs = TxtConnectionString.Text.Trim();
        var allDbs = RbAllDatabases?.IsChecked == true;
        var dbName = CmbDatabaseName.Text.Trim();

        try
        {
            await Task.Run(() =>
            {
                var settings = MongoClientSettings.FromConnectionString(cs);
                settings.ServerSelectionTimeout = TimeSpan.FromSeconds(8);
                settings.ConnectTimeout = TimeSpan.FromSeconds(8);
                var client = new MongoClient(settings);

                if (allDbs)
                {
                    client.GetDatabase("admin").RunCommand<BsonDocument>(new BsonDocument("ping", 1));
                    var dbs = client.ListDatabaseNames().ToList();
                    Dispatcher.Invoke(() =>
                    {
                        TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x82));
                        TxtStatus.Text = $"✓ Connected — {dbs.Count} database(s) found";
                    });
                }
                else
                {
                    var database = client.GetDatabase(dbName);
                    database.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
                    var cols = database.ListCollectionNames().ToList();
                    Dispatcher.Invoke(() =>
                    {
                        TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x82));
                        TxtStatus.Text = $"✓ Connected — {cols.Count} collection(s) found";
                    });
                }
            });
        }
        catch (Exception ex)
        {
            TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0x53, 0x50));
            TxtStatus.Text = $"✗ {ex.Message}";
        }
        finally
        {
            BtnTest.IsEnabled = true;
            BtnOk.IsEnabled = true;
        }
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtConnectionString.Text))
        {
            TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0x53, 0x50));
            TxtStatus.Text = "Connection string is required.";
            return;
        }

        if (RbSpecificDatabase?.IsChecked == true && string.IsNullOrWhiteSpace(CmbDatabaseName.Text))
        {
            TxtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0x53, 0x50));
            TxtStatus.Text = "Database name is required.";
            return;
        }

        SaveToProps();
        DialogResult = true;
    }

    private void BtnBrowseOverrides_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select Schema Overrides File",
            Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = false,
        };

        if (!string.IsNullOrWhiteSpace(TxtSchemaOverridesPath.Text))
            dlg.FileName = TxtSchemaOverridesPath.Text;

        if (dlg.ShowDialog() == true)
            TxtSchemaOverridesPath.Text = dlg.FileName;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
        => DialogResult = false;
}
