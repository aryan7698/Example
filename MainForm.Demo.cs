using MapQuest.Coordinates;
using MapQuest.FeatureProviders;
using MapQuest.Features;
using MapQuest.Layers;
using System;
using System.Collections.Generic;

namespace VehicleSimulationApp
{
    /// <summary>
    /// ここはサンプルを動かすためだけの処理です。MQD の使いかたとは関係ありません。
    ///
    /// 入っているもの
    ///   ・架空の車両データの作成（車番・行先・状態をでたらめに割り当てる）
    ///   ・でたらめな移動（道路は無視して直線で動かす）
    ///   ・動作確認用の処理（ステータス表示の更新）
    ///
    /// 実際のシステムでは、この部分が本物の車両データと位置情報に置き換わります。
    /// MQD の使いかたそのものは MainForm.cs を見てください。
    /// </summary>
    public sealed partial class MainForm
    {
        // ──────────────────────────────────────────────
        // 架空の車両データ
        // ──────────────────────────────────────────────

        /// <summary>行先の候補です。賃走の車両にだけ割り当てます。</summary>
        private static readonly string[] Destinations =
        {
            "金山", "栄", "大須", "伏見", "千代田", "正木", "平和", "新栄", "大井町", "伊勢山"
        };

        /// <summary>車両が動き回る範囲（地図座標）です。</summary>
        private double minX, minY, width, height;

        /// <summary>1 回の更新で進む量の基準です。画面の大きさから決めます。</summary>
        private double stepBaseX, stepBaseY;

        /// <summary>
        /// 本物のシステムで、1台の車両から次の位置情報が届くまでの間隔(ミリ秒)です。
        /// </summary>
        private const int PositionUpdateIntervalMs = 3000;

        /// <summary>
        /// 車両が動き回る範囲を決めます。地図データ全体（全メッシュ）を使います。
        /// 階層の範囲が取得できないときは、開いたときの画面範囲を使います。
        ///
        /// あわせて、1 回の移動量の基準を画面の大きさから決めます。
        /// こうしておくと、走行範囲を広げても画面上の動きの速さは変わりません。
        /// </summary>
        private void DecideTravelArea()
        {
            // 開いたときの画面範囲（移動量の基準に使います）。
            double sx1 = 24, sy1 = 24, sx2 = map.ClientSize.Width - 24, sy2 = map.ClientSize.Height - 24;
            map.DisplayTransform.DisplayToWorld(ref sx1, ref sy1);
            map.DisplayTransform.DisplayToWorld(ref sx2, ref sy2);
            stepBaseX = Math.Abs(sx2 - sx1);
            stepBaseY = Math.Abs(sy2 - sy1);

            // 走行範囲は地図データ全体。
            double x1 = double.MaxValue, y1 = double.MaxValue;
            double x2 = double.MinValue, y2 = double.MinValue;

            foreach (ILayer mapLayer in map.LayerManager.Layers)
            {
                Envelope envelope = mapLayer == null ? null : mapLayer.Envelope;
                if (envelope == null || envelope.IsNull) continue;
                x1 = Math.Min(x1, envelope.MinX); y1 = Math.Min(y1, envelope.MinY);
                x2 = Math.Max(x2, envelope.MaxX); y2 = Math.Max(y2, envelope.MaxY);
            }

            if (x2 - x1 > 0 && y2 - y1 > 0)
            {
                minX = x1; minY = y1; width = x2 - x1; height = y2 - y1;
            }
            else
            {
                minX = Math.Min(sx1, sx2); minY = Math.Min(sy1, sy2);
                width = stepBaseX; height = stepBaseY;
            }
        }

        /// <summary>
        /// 車両の次の位置を求めます。道路は見ずに、決められた向きへまっすぐ進みます。
        /// 範囲の端まで行った車両は、反対側から入り直します。
        ///
        /// 移動量(DemoVx/DemoVy)は本物のシステムには存在しない、デモ専用の値です。
        /// 属性(DBスキーマ)には入れず、Feature の独自プロパティとして持たせています。
        /// </summary>
        private Coordinate NextDemoPosition(Feature feature)
        {
            Coordinate c = feature.Geometry.Coordinates[0];
            double vx = (double)feature["DemoVx"];
            double vy = (double)feature["DemoVy"];
            double x = minX + Wrap(c.X - minX + vx, width);
            double y = minY + Wrap(c.Y - minY + vy, height);
            return new Coordinate(x, y);
        }

        /// <summary>
        /// 車両ごとの移動方向・速さを決めて、Feature の独自プロパティ(DemoVx/DemoVy)に持たせます。
        /// 毎回同じ配置・動きになるよう、呼び出し元と同じ乱数(random)をそのまま使います。
        ///
        /// あわせて、この車両の「次回、位置情報が届く時刻」も決めます。
        /// お客様の実システムでは、車両ごとにバラバラのタイミングで3秒おきに位置情報が
        /// 届くとのことなので、全車両が一斉に動くのではなく、最初の1回だけ 0～3秒の
        /// 範囲でランダムにずらしておくことで、それ以降は各車両が自分のペースで
        /// 3秒おきに動くという状態を疑似的に再現しています。
        /// </summary>
        private void SetDemoVelocity(Feature feature, bool isStopped, Random random)
        {
            double vx = 0, vy = 0;

            if (!isStopped)
            {
                double direction = random.NextDouble() * Math.PI * 2;
                double speed = 0.004 + random.NextDouble() * 0.006;
                vx = Math.Cos(direction) * stepBaseX * speed;
                vy = Math.Sin(direction) * stepBaseY * speed;
            }

            feature["DemoVx"] = vx;
            feature["DemoVy"] = vy;
            feature["DemoNextUpdateMs"] = Environment.TickCount + random.Next(PositionUpdateIntervalMs);
        }

        /// <summary>
        /// 今、位置情報が届いたことにする車両だけを選びます。
        ///
        /// 本物のシステムでは、この判定そのものが不要です。位置情報が届いた車両を
        /// その都度 Update するだけで済みます。デモでは1本の共有タイマーで全車両分を
        /// 代用しているため、車両ごとに持たせた「次回更新予定時刻」と現在時刻を比べて
        /// 選び出しています。選ばれた車両は、次回の予定時刻をその場で3秒先に進めます。
        /// </summary>
        private IEnumerable<Feature> GetDueVehicles()
        {
            int now = Environment.TickCount;

            foreach (Feature feature in m_vehicleFeatures)
            {
                int nextUpdateMs = (int)feature["DemoNextUpdateMs"];
                if (now - nextUpdateMs < 0) continue; // まだこの車両の番ではない

                feature["DemoNextUpdateMs"] = now + PositionUpdateIntervalMs;
                yield return feature;
            }
        }

        /// <summary>値を 0 以上 length 未満に収めます。端を越えたら反対側に回します。</summary>
        private static double Wrap(double value, double length)
        {
            return (value % length + length) % length;
        }

        /// <summary>
        /// 1 回の更新が終わるたびに呼ばれます。ステータス表示だけを更新します。
        /// </summary>
        private void DemoAfterTick(long elapsedMilliseconds)
        {
            status.Text = string.Format("更新 {0} 回目｜前回の更新にかかった時間：{1} ms｜車両 {2} 台",
                updates, elapsedMilliseconds, m_vehicleFeatures.Count);
        }
    }
}
