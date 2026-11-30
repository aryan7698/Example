using MapQuest.Components;
using MapQuest.Coordinates;
using MapQuest.Database;
using MapQuest.FeatureProviders;
using MapQuest.Features;
using MapQuest.Layers;
using MapQuest.Modes;
using MapQuest.Overlap;
using MapQuest.Queries;
using MapQuest.Styles;
using MapQuest.Themes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace VehicleSimulationApp
{
    /// <summary>
    /// MQD5 で「車両動体表示」を行うサンプルです。
    ///
    /// このサンプルでできること
    ///   ・透過アイコンを表示する
    ///   ・車両ごとに違うアイコンを出し分ける（賃走／空車、停止中、バック中）
    ///   ・アイコンを車両ごとに違う向きで表示する
    ///   ・車番と行先をラベルで表示する
    ///   ・ラベルが重なったときに自動でずらす（重なり回避）
    ///   ・縮尺を変えてもアイコンと文字の大きさを変えない
    ///   ・ドラッグした四角の中の車両をまとめて取り出す
    ///
    /// ── ファイルの分けかた ──────────────────────────
    /// このファイル（MainForm.cs）には、MQD の使いかたそのものだけを書いています。
    /// お客様のシステムに取り込む際に参考にしていただくのは、このファイルです。
    ///
    /// もう一方の MainForm.Demo.cs には、サンプルを動かすためだけの処理
    /// （架空の車両データの作成、でたらめな移動、動作確認用の処理）をまとめています。
    /// 実際のシステムでは、この部分が本物の車両データに置き換わります。
    ///
    /// 処理の流れは InitializeSimulation() の「手順1」～「手順6」を順番に読んでください。
    /// </summary>
    public sealed partial class MainForm : Form
    {
        // ──────────────────────────────────────────────
        // 設定値
        // ──────────────────────────────────────────────

        /// <summary>画面に出す車両の台数です。</summary>
        private const int VehicleCount = 200;

        // アイコン（イメージシンボル）の番号です。
        // 画像は MapData\SampleMap01\NSEICONS フォルダーに置いてあります。
        // ファイル名の数字(4桁)がそのままシンボル番号になります。0003.png なら 3 番です。
        private const int SymbolOccupiedMoving = 1;    // 賃走・走行中 … 赤い矢印
        private const int SymbolVacantMoving = 2;      // 空車・走行中 … 緑の矢印
        private const int SymbolOccupiedStopped = 3;   // 賃走・停止中 … 赤い矢印＋赤い丸
        private const int SymbolVacantStopped = 4;     // 空車・停止中 … 緑の矢印＋赤い丸
        private const int SymbolOccupiedReversing = 5; // 賃走・バック中 … 赤い矢印＋かっこ
        private const int SymbolVacantReversing = 6;   // 空車・バック中 … 緑の矢印＋かっこ

        /// <summary>車両アイコンのサイズ。単位はピクセル。</summary>
        private const int SymbolSizeInPixel = 24;

        // 属性「状態」に入れる文字列です。
        private const string StatusVacant = "空車";
        private const string StatusOccupied = "実車";

        // ──────────────────────────────────────────────
        // 画面の部品
        // ──────────────────────────────────────────────

        private readonly MapComponent map = new MapComponent();

        // このタイマーは「画面をどのくらいの粒度で更新しにいくか」を決めるだけで、
        // 車両1台ごとの更新間隔(3秒)そのものではありません(MainForm.Demo.cs参照)。
        private readonly Timer timer = new Timer { Interval = 200 };
        private readonly Label status = new Label();
        private readonly Button pause = new Button { Text = "一時停止", AutoSize = true, Enabled = false };

        // ──────────────────────────────────────────────
        // 内部で持つデータ
        // ──────────────────────────────────────────────

        // 状態はすべて Feature の属性(Attributes)側に持たせるので、専用のクラスは持ちません。
        private readonly List<Feature> m_vehicleFeatures = new List<Feature>();
        private FeatureLayer m_memoryLayer;
        private AttributesSchemaList m_attrSchema;
        private readonly List<Feature> m_picked = new List<Feature>();
        private int updates;

        public MainForm()
        {
            Text = "MQD 車両動体表示サンプル";
            ClientSize = new Size(1280, 850);
            MinimumSize = new Size(800, 550);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Yu Gothic UI", 10);

            var bar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 55,
                Padding = new Padding(10),
                BackColor = Color.FromArgb(236, 243, 250)
            };
            bar.Controls.Add(pause);
            bar.Controls.Add(new Label
            {
                AutoSize = true,
                Margin = new Padding(16, 7, 0, 0),
                Text = "赤＝賃走／緑＝空車　丸つき＝停止中　かっこつき＝バック中　｜　ドラッグで範囲内の車両を抽出　｜　ホイールで拡大縮小"
            });
            pause.Click += delegate
            {
                timer.Enabled = !timer.Enabled;
                pause.Text = timer.Enabled ? "一時停止" : "再開";
            };

            status.Dock = DockStyle.Bottom;
            status.Height = 36;
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.Padding = new Padding(10, 0, 0, 0);
            status.Text = "地図を読み込んでいます…";

            map.Dock = DockStyle.Fill;

            Controls.Add(map);
            Controls.Add(status);
            Controls.Add(bar);

            timer.Tick += Tick;
            Shown += delegate { InitializeSimulation(); };
        }

        /// <summary>
        /// 地図を開いて、車両を配置するまでの一連の処理です。
        /// </summary>
        private void InitializeSimulation()
        {
            try
            {
                // ── 手順1　地図を開く ─────────────────────────
                var inf = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\MapData\SampleMap01\Map01.inf");
                var mdb = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\MapData\SampleMap01\Map01.mdb");
                map.Open(inf, mdb, 2500);
                map.ModeManager.ZoomDisabled = false;

                // ── 手順2　階層にアイコンのスタイルを設定する ──
                m_memoryLayer = (FeatureLayer)map.LayerManager.HighlightLayers[0];
                StyleList styles = m_memoryLayer.Styles;
                styles.Clear();
                var symbolInfo = new ImageSymbolInfo(-1); // シンボル番号を固定せず、Feature 側のプロパティで決める
                var symbolStyle = new SymbolStyle(symbolInfo);
                symbolStyle.UnitType = StyleUnitType.Pixel;
                styles.Add(symbolStyle);

                // ── 手順3　属性として車両情報を準備する。本来はもともと属性DB側にある情報ですが、今回は説明のため動的に自作します ──
                var fc = (FeatureClass)m_memoryLayer.FeatureClass;
                m_attrSchema = new AttributesSchemaList("車両情報");
                m_attrSchema.Add(new AttributesSchema(typeof(string), "車両番号", 0, 32, false, false, true, false, 0, 0));
                m_attrSchema.Add(new AttributesSchema(typeof(string), "状態", 1, 8, false, false, false, false, 0, 0));
                m_attrSchema.Add(new AttributesSchema(typeof(string), "行先", 2, 32, false, true, false, false, 0, 0));
                m_attrSchema.Add(new AttributesSchema(typeof(bool), "バック中", 3, 0, false, false, false, false, 0, 0));
                m_attrSchema.Add(new AttributesSchema(typeof(bool), "停車中", 4, 0, false, false, false, false, 0, 0));
                fc.Schema.AttributesSchemaLists = new[] { m_attrSchema };

                // ── 手順4　属性情報に基づいてラベル主題図を設定する ────────────
                var themes = new ThemeList();
                // 賃走用（赤いラベル）。車番の下に行先も表示します。
                themes.Add(CreateLabelThemeFor(
                    "賃走ラベル",
                    Color.FromArgb(235, 255, 105, 105),
                    new[] { "車両番号", "行先" },
                    "[状態] = '" + StatusOccupied + "'"));
                // 空車用（緑のラベル）。空車に行先はないので車番だけです。
                themes.Add(CreateLabelThemeFor(
                    "空車ラベル",
                    Color.FromArgb(235, 120, 225, 120),
                    new[] { "車両番号" },
                    "[状態] = '" + StatusVacant + "'"));
                m_memoryLayer.Themes = themes;
                foreach (Theme theme in themes)
                {
                    ((LabelTheme)theme).Update();
                    theme.Visible = true;
                }

                // ── 手順5　車両を作成してメモリ階層に書き込む ──
                GenerateVehicles(VehicleCount);

                // ── 手順6　矩形選択モードを設定する ───────────
                SetRectangleSelectMode();

                map.Refresh(true);

                pause.Enabled = true;
                timer.Start();
            }
            catch (Exception ex) { HandleError(ex); }
        }

        /// <summary>
        /// ラベル主題図を 1 つ作ります。箱の色と、表示する項目を指定します。
        /// </summary>
        /// <param name="name">主題図の名前。</param>
        /// <param name="bgColor">ラベルの箱の色。</param>
        /// <param name="fieldNames">表示する項目名。指定した順に上から並びます。</param>
        /// <param name="sqlCondition">この主題図を適用する車両を絞り込むSQL条件（WHERE句、"WHERE"は含めない）。</param>
        private LabelTheme CreateLabelThemeFor(string name, Color bgColor, string[] fieldNames, string sqlCondition)
        {
            var labelTheme = new LabelTheme(name);
            labelTheme.Fields = new ThemeFieldList();

            // この条件に一致する車両だけにラベルを描画します。
            // 付け忘れると「賃走ラベル」「空車ラベル」の両方が全車両に描画され、
            // 同じ位置で重なってどちらか一方しか見えなくなります。
            labelTheme.Filter = FilterFactory.CreateFactory()
                .CreateSqlFilter(m_attrSchema.TableName, sqlCondition, false);

            // 表示したいフィールドを順番に追加します。
            foreach (string fieldName in fieldNames)
            {
                labelTheme.Fields.Add(new ThemeField(ThemeDataType.String, "車両情報", fieldName));
            }

            // Vertical にすると項目が上下に並びます。Horizontal は横一列になります。
            labelTheme.LayoutType = LabelLayoutType.Vertical;

            // 文字のスタイルを設定します。
            var font = new FontInfo("Yu Gothic UI", 9.0f, Color.Black);
            labelTheme.DefaultStyle = new TextStyle(new FontTextInfo(font));
            labelTheme.DefaultStyle.Alignment = StyleAlignment.TopCenter;
            labelTheme.DefaultStyle.UnitType = StyleUnitType.Point;
            var frame = new BorderBackgroundInfo(new SolidFillInfo(bgColor));// 文字の枠囲み
            frame.Clearance = new SizeF(5, 3); // 文字と枠のあいだの余白です
            labelTheme.DefaultStyle.Background = frame;

            // オフセットを調整して車両シンボルとの位置を調整します。
            labelTheme.OffsetUnitType = StyleUnitType.Pixel;
            labelTheme.XOffset = 0;
            labelTheme.YOffset = 16;
            labelTheme.WantArrow = false;

            // ▼ ラベルの重なり回避 ▼
            // IsResolve      … この主題図を重なり回避の対象にする
            // IsRelocation   … 重なったときにラベルを自動で移動する
            // ResolveMethod  … 移動しても避けられないラベルは隠す
            // ResolveDefaultAlignment … 避ける必要がないときに置く位置
            labelTheme.IsResolve = true;
            labelTheme.IsRelocation = true;
            labelTheme.ResolveMethod = ResolveMethod.MoveHide;
            labelTheme.ResolveDefaultAlignment = StyleAlignment.TopCenter;

            labelTheme.Level = ThemeLevel.PostLayer; // 地物の上にラベルを描画
            return labelTheme;
        }

        /// <summary>
        /// 属性(状態・バック中・停車中)からアイコン番号を決めます。専用クラスは持たず、判定はここに集約します。
        /// </summary>
        private int GetSymbolNumber(bool isOccupied, bool isStopped, bool isReversing)
        {
            if (isReversing) return isOccupied ? SymbolOccupiedReversing : SymbolVacantReversing;
            if (isStopped) return isOccupied ? SymbolOccupiedStopped : SymbolVacantStopped;
            return isOccupied ? SymbolOccupiedMoving : SymbolVacantMoving;
        }

        /// <summary>
        /// 車両1台ぶんのシンボルを作り、メモリ階層に書き込みます。状態はすべて属性として保持します。
        /// </summary>
        private Feature CreateVehicleFeature(string id, Coordinate position, short angle,
            string vehicleNumber, bool isOccupied, bool isStopped, bool isReversing, string destination)
        {
            FeatureFactory factory = m_memoryLayer.FeatureClass.Factory;
            Feature feature = factory.Create(id, factory.GeometryFactory.CreatePoint(position));

            // ── 見た目(表示専用プロパティ) ──
            feature.SetProperty("#SymbolType", SymbolType.Image);
            feature.SetProperty("#SymbolNumber", (short)GetSymbolNumber(isOccupied, isStopped, isReversing));
            feature.SetProperty("#Angle", angle);
            feature.SetProperty("#Unit", StyleUnitType.Pixel);
            feature.SetProperty("#SymbolWidth", SymbolSizeInPixel);
            feature.SetProperty("#SymbolHeight", SymbolSizeInPixel);

            // ── 属性(状態の唯一の管理場所) ──
            var attributes = new Attributes(m_attrSchema);
            attributes["車両番号"] = vehicleNumber;
            attributes["状態"] = isOccupied ? StatusOccupied : StatusVacant;
            attributes["行先"] = isOccupied ? destination : "";
            attributes["バック中"] = isReversing;
            attributes["停車中"] = isStopped;

            var attributesList = new AttributesList();
            attributesList.Add(attributes);
            feature[m_attrSchema.TableName] = attributesList;

            m_memoryLayer.FeatureClass.Writer.Write(feature);
            return feature;
        }

        /// <summary>
        /// 指定台数ぶんの架空の車両を初回に書き込みます。
        /// </summary>
        private void GenerateVehicles(int count)
        {
            DecideTravelArea();

            var random = new Random(100);
            int columns = (int)Math.Ceiling(Math.Sqrt(count));
            int rows = (int)Math.Ceiling((double)count / columns);

            for (int i = 0; i < count; i++)
            {
                bool isStopped = random.NextDouble() < 0.3;
                bool isReversing = !isStopped && random.NextDouble() < 0.1;
                bool isOccupied = random.NextDouble() < 0.5;

                string number = (101 + i).ToString();
                string destination = isOccupied ? Destinations[random.Next(Destinations.Length)] : "";

                double x = minX + width * ((i % columns + 0.5 + random.NextDouble() * 0.3) / columns);
                double y = minY + height * ((i / columns + 0.5 + random.NextDouble() * 0.3) / rows);
                short angle = (short)random.Next(0, 360);

                Feature feature = CreateVehicleFeature("Vehicle-" + i.ToString("D4"), new Coordinate(x, y), angle,
                    number, isOccupied, isStopped, isReversing, destination);

                // 移動方向はデモ専用の情報なので、属性(DBスキーマ)には入れず
                // Feature の独自プロパティとして持たせます(MainForm.Demo.cs参照)。
                SetDemoVelocity(feature, isStopped, random);
                m_vehicleFeatures.Add(feature);
            }
        }

        /// <summary>
        /// 地図上をドラッグして、四角の中に入った車両をまとめて取り出せるようにします。
        ///
        ///   SelectType = Rectangle  … 四角形で選ぶモードにします。
        ///                             Circle や Polygon を指定することもできます。
        ///   MultiSelect = true      … 複数の車両をまとめて選べるようにします。
        ///   AllowPointSelect = false … クリックによる 1 台選択は使いません。
        ///                             ドラッグした範囲での抽出だけにします。
        ///   Highlight = false       … 選んだ車両に選択マークを付けません。
        ///                             true にすると、選ばれたシンボルが強調表示されます。
        ///
        /// 選択中は Selecting が 1 件ずつ、最後に End が 1 回だけ呼ばれます。
        /// そこで Selecting で車両をためて、End でまとめて表示しています。
        /// </summary>
        private void SetRectangleSelectMode()
        {
            map.ModeManager.ChangeMode(ModeType.Select);

            var selectMode = (SelectMode)map.ModeManager.Mode;
            selectMode.FeatureLayers = new ILayer[] { m_memoryLayer };
            selectMode.SelectType = SelectionType.Rectangle;
            selectMode.MultiSelect = true;
            selectMode.AllowPointSelect = false; // クリックでの 1 台選択は使いません。
            selectMode.DragScroll = false;       // ドラッグは地図移動ではなく範囲選択に使います。
            selectMode.Highlight = false;        // 選択マークを表示しません。

            map.ModeManager.Selection += ModeManager_Selection;
        }

        /// <summary>
        /// 選択されたときに呼ばれるイベントハンドラーです。範囲内の車両を集めて一覧で表示します。
        /// </summary>
        private void ModeManager_Selection(object sender, SelectionEventArgs args)
        {
            if (args.Status == SelectionStatus.Begin)
            {
                m_picked.Clear();
                return;
            }

            if (args.Status == SelectionStatus.Selecting)
            {
                if (args.Current != null) m_picked.Add(args.Current);
                return;
            }

            if (args.Status != SelectionStatus.End) return;

            if (m_picked.Count == 0)
            {
                MessageBox.Show(this, "範囲内に車両はありませんでした。", "車両の抽出",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            ShowPickedVehicles();
            m_picked.Clear();
        }

        /// <summary>
        /// 抽出した車両を、車番・状態・行先の順に並べて表示します。単なるデモ表示なので簡素にしています。
        /// </summary>
        private void ShowPickedVehicles()
        {
            const int maxLines = 30; // 多すぎると読めないので先頭だけ出します。

            var text = new StringBuilder();
            text.AppendLine("範囲内の車両：" + m_picked.Count + " 台");
            text.AppendLine();

            int shown = 0;
            foreach (Feature feature in m_picked)
            {
                if (shown >= maxLines) break;

                // 状態は Feature の属性から直接読みます("テーブル名/フィールド名" 形式)。
                string number = (string)feature["車両情報/車両番号"];
                string state = (string)feature["車両情報/状態"];
                string destination = (string)feature["車両情報/行先"];

                text.AppendLine(string.Format("{0,-6} {1,-4} {2}", number, state, destination));
                shown++;
            }

            if (m_picked.Count > shown) text.AppendLine("… ほか " + (m_picked.Count - shown) + " 台");

            MessageBox.Show(this, text.ToString(), "車両の抽出",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ──────────────────────────────────────────────
        // 位置情報の更新
        // ──────────────────────────────────────────────

        /// <summary>
        /// 一定間隔で呼ばれます。今回のタイミングで更新が来た車両だけを動かして、
        /// 地図を 1 回だけ描き直します（全車両が一斉に動くわけではありません）。
        /// </summary>
        private void Tick(object sender, EventArgs e)
        {
            try
            {
                var watch = Stopwatch.StartNew();
                UpdateVehiclePositions();
                updates++;
                watch.Stop();
                DemoAfterTick(watch.ElapsedMilliseconds);
            }
            catch (Exception ex) { HandleError(ex); }
        }

        /// <summary>
        /// 走行中かつ、ちょうど位置情報が届いた車両の位置を更新して、地図を描き直します。
        ///
        /// 対象車両が複数いても、1 台動かすたびに描き直すのではなく、
        /// まとめて更新してから最後に 1 回だけ描き直すのが速いです。
        /// RefreshWithoutLayers() は背景の地図を描き直さないので、Refresh() より軽くなります。
        /// </summary>
        private void UpdateVehiclePositions()
        {
            foreach (Feature feature in GetDueVehicles())
            {
                // 停止中かどうかも Feature の属性から直接読みます。
                bool isStopped = (bool)feature["車両情報/停車中"];
                if (isStopped) continue;

                // 次の位置を求めます。サンプルでは架空の動きです（MainForm.Demo.cs）。
                feature.Geometry.Coordinates[0] = NextDemoPosition(feature);

                m_memoryLayer.FeatureClass.Writer.Update(feature);
            }

            // 更新してから、まとめて 1 回だけ描き直します。
            map.RefreshWithoutLayers();
        }

        private void HandleError(Exception ex)
        {
            timer.Stop();
            pause.Enabled = false;
            status.Text = "処理を停止しました：" + ex.Message;
            MessageBox.Show(this, ex.Message, "車両動体表示サンプル", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            timer.Stop();
            try { map.Close(); }
            finally { base.OnFormClosed(e); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
