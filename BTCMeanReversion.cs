#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows.Media;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.DrawingTools;
using NinjaTrader.NinjaScript.Indicators;
#endregion

namespace NinjaTrader.NinjaScript.Strategies
{
	public class BTCMeanReversion : Strategy
	{
		#region Variables

		private int			currentDirection;	// 1=long, -1=short, 0=flat
		private double		entryPrice;
		private DateTime	entryTime;

		// Stats
		private int			statLongCount;
		private int			statShortCount;
		private int			statTPCount;
		private int			statSLCount;
		private int			statMiddleExitCount;
		private int			statADXBlocked;

		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description					= "BTC Mean Reversion - Bollinger Bands + RSI + ADX. Trade les ranges, complementaire au BTCMomentumFVG.";
				Name						= "BTCMeanReversion";
				Calculate					= Calculate.OnBarClose;
				EntriesPerDirection			= 1;
				EntryHandling				= EntryHandling.AllEntries;
				IsExitOnSessionCloseStrategy = false;
				IsFillLimitOnTouch			= false;
				MaximumBarsLookBack			= MaximumBarsLookBack.Infinite;
				StartBehavior				= StartBehavior.WaitUntilFlat;
				IsInstantiatedOnEachOptimizationIteration = true;

				// Bollinger Bands
				EnableBollinger				= true;
				BollingerPeriod				= 20;
				BollingerStdDev				= 2.0;

				// Keltner Channel
				EnableKeltner				= false;
				KeltnerPeriod				= 20;
				KeltnerATRMultiplier		= 1.5;

				// Z-Score
				EnableZScore				= false;
				ZScorePeriod				= 20;
				ZScoreThreshold				= 2.0;

				// RSI
				EnableRSI					= true;
				RSIPeriod					= 14;
				RSIOversold					= 30;
				RSIOverbought				= 70;

				// ADX (filtre range)
				EnableADXFilter				= true;
				ADXMaximum					= 20;
				ADXPeriod					= 14;

				// Sorties
				TPMode						= 0;	// 0 = Bollinger middle, 1 = % fixe
				TPFixedPct					= 1.0;
				SLPct						= 2.0;
				MaxTradeDurationH			= 72;

				// Filtre jours
				TradeLundi					= true;
				TradeMardi					= true;
				TradeMercredi				= false;
				TradeJeudi					= true;
				TradeVendredi				= true;
				TradeSamedi					= true;
				TradeDimanche				= true;
			}
			else if (State == State.Configure)
			{
				currentDirection	= 0;
				entryPrice		= 0;
				entryTime		= DateTime.MinValue;

				statLongCount		= 0;
				statShortCount		= 0;
				statTPCount			= 0;
				statSLCount			= 0;
				statMiddleExitCount	= 0;
				statADXBlocked		= 0;
			}
			else if (State == State.DataLoaded)
			{
				// Afficher les indicateurs actifs sur le chart
				if (EnableBollinger)
					AddChartIndicator(Bollinger(BollingerStdDev, BollingerPeriod));

				if (EnableKeltner)
				{
					var kc = KeltnerChannel(KeltnerATRMultiplier, KeltnerPeriod);
					kc.Plots[0].Brush = Brushes.Cyan;		// Upper
					kc.Plots[1].Brush = Brushes.Cyan;		// Middle
					kc.Plots[2].Brush = Brushes.Cyan;		// Lower
					AddChartIndicator(kc);
				}

				if (EnableRSI)
					AddChartIndicator(RSI(RSIPeriod, 3));

				if (EnableADXFilter)
					AddChartIndicator(ADX(ADXPeriod));

				if (EnableZScore)
				{
					// Z-Score n'est pas un indicateur natif, on affiche la SMA comme reference
					var sma = SMA(Close, ZScorePeriod);
					sma.Plots[0].Brush = Brushes.Yellow;
					AddChartIndicator(sma);
				}
			}
			else if (State == State.Terminated)
			{
				if (SystemPerformance != null && SystemPerformance.AllTrades.Count > 0)
					PrintStats();
			}
		}

		protected override void OnBarUpdate()
		{
			if (CurrentBar < Math.Max(Math.Max(BollingerPeriod, KeltnerPeriod), Math.Max(Math.Max(RSIPeriod, ADXPeriod), ZScorePeriod)) + 5)
				return;

			// Filtre jour
			if (!IsDayAllowed())
				return;

			// Gerer les sorties si en position
			if (currentDirection != 0)
				CheckExits();

			// Chercher des entrees si flat
			if (currentDirection == 0)
				CheckEntries();
		}

		#region Entries

		private void CheckEntries()
		{
			// Au moins un indicateur d'entree doit etre actif
			if (!EnableBollinger && !EnableKeltner && !EnableZScore && !EnableRSI)
				return;

			// Filtre ADX : on ne trade que si ADX < seuil (range)
			if (EnableADXFilter && ADX(ADXPeriod)[0] >= ADXMaximum)
			{
				statADXBlocked++;
				return;
			}

			// Bollinger
			double bollingerUpper	= Bollinger(BollingerStdDev, BollingerPeriod).Upper[0];
			double bollingerLower	= Bollinger(BollingerStdDev, BollingerPeriod).Lower[0];
			bool bollingerLong	= !EnableBollinger || Close[0] <= bollingerLower;
			bool bollingerShort	= !EnableBollinger || Close[0] >= bollingerUpper;

			// Keltner Channel
			double keltnerUpper = 0, keltnerLower = 0;
			bool keltnerLong = true, keltnerShort = true;
			if (EnableKeltner)
			{
				double keltnerMiddle = EMA(Close, KeltnerPeriod)[0];
				double atr = ATR(KeltnerPeriod)[0];
				keltnerUpper = keltnerMiddle + KeltnerATRMultiplier * atr;
				keltnerLower = keltnerMiddle - KeltnerATRMultiplier * atr;
				keltnerLong = Close[0] <= keltnerLower;
				keltnerShort = Close[0] >= keltnerUpper;
			}

			// Z-Score
			bool zScoreLong = true, zScoreShort = true;
			double zScore = 0;
			if (EnableZScore)
			{
				double mean = SMA(Close, ZScorePeriod)[0];
				double sumSq = 0;
				for (int i = 0; i < ZScorePeriod; i++)
					sumSq += (Close[i] - mean) * (Close[i] - mean);
				double stdDev = Math.Sqrt(sumSq / ZScorePeriod);
				zScore = stdDev > 0 ? (Close[0] - mean) / stdDev : 0;
				zScoreLong = zScore <= -ZScoreThreshold;
				zScoreShort = zScore >= ZScoreThreshold;
			}

			// RSI
			double rsiValue = RSI(RSIPeriod, 3)[0];
			bool rsiLong	= !EnableRSI || rsiValue <= RSIOversold;
			bool rsiShort	= !EnableRSI || rsiValue >= RSIOverbought;

			// LONG : tous les indicateurs actifs doivent confirmer
			if (bollingerLong && keltnerLong && zScoreLong && rsiLong)
			{
				statLongCount++;
				entryPrice = Close[0];
				entryTime = Time[0];
				currentDirection = 1;

				Print(Time[0] + " | MEAN REV LONG | Price=" + Close[0].ToString("F2")
					+ (EnableBollinger ? " | BB Lower=" + bollingerLower.ToString("F2") : "")
					+ (EnableKeltner ? " | Kelt Lower=" + keltnerLower.ToString("F2") : "")
					+ (EnableZScore ? " | Z=" + zScore.ToString("F2") : "")
					+ (EnableRSI ? " | RSI=" + rsiValue.ToString("F1") : "")
					+ " | ADX=" + ADX(ADXPeriod)[0].ToString("F1"));

				EnterLong("MR_Long");
			}
			// SHORT : tous les indicateurs actifs doivent confirmer
			else if (bollingerShort && keltnerShort && zScoreShort && rsiShort)
			{
				statShortCount++;
				entryPrice = Close[0];
				entryTime = Time[0];
				currentDirection = -1;

				Print(Time[0] + " | MEAN REV SHORT | Price=" + Close[0].ToString("F2")
					+ (EnableBollinger ? " | BB Upper=" + bollingerUpper.ToString("F2") : "")
					+ (EnableKeltner ? " | Kelt Upper=" + keltnerUpper.ToString("F2") : "")
					+ (EnableZScore ? " | Z=" + zScore.ToString("F2") : "")
					+ (EnableRSI ? " | RSI=" + rsiValue.ToString("F1") : "")
					+ " | ADX=" + ADX(ADXPeriod)[0].ToString("F1"));

				EnterShort("MR_Short");
			}
		}

		#endregion

		#region Exits

		private void CheckExits()
		{
			double bollingerMiddle = Bollinger(BollingerStdDev, BollingerPeriod)[0];
			double keltnerMiddle = EnableKeltner ? EMA(Close, KeltnerPeriod)[0] : 0;
			double zScoreMiddle = EnableZScore ? SMA(Close, ZScorePeriod)[0] : 0;

			// 1. Stop Loss
			if (SLPct > 0)
			{
				double slLevel = currentDirection == 1
					? entryPrice * (1 - SLPct / 100.0)
					: entryPrice * (1 + SLPct / 100.0);

				if ((currentDirection == 1 && Close[0] <= slLevel) ||
					(currentDirection == -1 && Close[0] >= slLevel))
				{
					Print(Time[0] + " | SL HIT | Price=" + Close[0].ToString("F2") + " | SL=" + slLevel.ToString("F2"));
					ClosePosition("SL");
					statSLCount++;
					return;
				}
			}

			// 2. Take Profit - retour a la moyenne
			if (TPMode == 0)
			{
				// Choisir la moyenne selon l'indicateur actif (priorite: Keltner > ZScore > Bollinger)
				double middle = bollingerMiddle;
				string middleName = "BB";
				if (EnableKeltner) { middle = keltnerMiddle; middleName = "Kelt"; }
				if (EnableZScore) { middle = zScoreMiddle; middleName = "ZScore"; }

				if ((currentDirection == 1 && Close[0] >= middle) ||
					(currentDirection == -1 && Close[0] <= middle))
				{
					Print(Time[0] + " | TP MIDDLE | Price=" + Close[0].ToString("F2") + " | " + middleName + " Middle=" + middle.ToString("F2"));
					ClosePosition("TP_Middle");
					statMiddleExitCount++;
					return;
				}
			}
			else if (TPMode == 1 && TPFixedPct > 0)
			{
				double tpLevel = currentDirection == 1
					? entryPrice * (1 + TPFixedPct / 100.0)
					: entryPrice * (1 - TPFixedPct / 100.0);

				if ((currentDirection == 1 && Close[0] >= tpLevel) ||
					(currentDirection == -1 && Close[0] <= tpLevel))
				{
					Print(Time[0] + " | TP FIXED | Price=" + Close[0].ToString("F2") + " | TP=" + tpLevel.ToString("F2"));
					ClosePosition("TP_Fixed");
					statTPCount++;
					return;
				}
			}

			// 3. Max duration
			if (MaxTradeDurationH > 0)
			{
				double hoursInTrade = (Time[0] - entryTime).TotalHours;
				if (hoursInTrade >= MaxTradeDurationH)
				{
					Print(Time[0] + " | MAX DURATION | " + hoursInTrade.ToString("F1") + "h >= " + MaxTradeDurationH + "h");
					ClosePosition("MaxDuration");
					return;
				}
			}
		}

		private void ClosePosition(string signal)
		{
			if (currentDirection == 1)
				ExitLong(signal, "MR_Long");
			else if (currentDirection == -1)
				ExitShort(signal, "MR_Short");

			currentDirection = 0;
			entryPrice = 0;
			entryTime = DateTime.MinValue;
		}

		#endregion

		#region Helpers

		private bool IsDayAllowed()
		{
			switch (Time[0].DayOfWeek)
			{
				case DayOfWeek.Monday:		return TradeLundi;
				case DayOfWeek.Tuesday:		return TradeMardi;
				case DayOfWeek.Wednesday:	return TradeMercredi;
				case DayOfWeek.Thursday:	return TradeJeudi;
				case DayOfWeek.Friday:		return TradeVendredi;
				case DayOfWeek.Saturday:	return TradeSamedi;
				case DayOfWeek.Sunday:		return TradeDimanche;
				default: return true;
			}
		}

		#endregion

		#region Stats

		private void PrintStats()
		{
			var all		= SystemPerformance.AllTrades;
			var longs	= SystemPerformance.LongTrades;
			var shorts	= SystemPerformance.ShortTrades;

			double totalPnL		= all.TradesPerformance.Currency.CumProfit;
			double longPnL		= longs.TradesPerformance.Currency.CumProfit;
			double shortPnL		= shorts.TradesPerformance.Currency.CumProfit;
			int totalCount		= all.Count;
			int longCount		= longs.Count;
			int shortCount		= shorts.Count;
			int longWins		= longs.WinningTrades.Count;
			int shortWins		= shorts.WinningTrades.Count;
			int totalWins		= all.WinningTrades.Count;
			double avgWin		= totalWins > 0 ? all.WinningTrades.TradesPerformance.Currency.CumProfit / totalWins : 0;
			int totalLosses		= all.LosingTrades.Count;
			double avgLoss		= totalLosses > 0 ? all.LosingTrades.TradesPerformance.Currency.CumProfit / totalLosses : 0;

			Print("========================================");
			Print("    BTC MEAN REVERSION - STATS FINALES  ");
			Print("========================================");
			Print("");
			Print("--- COMPTEURS ---");
			Print("Total trades       : " + totalCount);
			Print("Signaux Long       : " + statLongCount);
			Print("Signaux Short      : " + statShortCount);
			Print("ADX bloques        : " + statADXBlocked);
			Print("Sorties TP Middle  : " + statMiddleExitCount);
			Print("Sorties TP Fixed   : " + statTPCount);
			Print("Sorties SL         : " + statSLCount);
			Print("");
			Print("--- LONG ---");
			Print("Trades Long        : " + longCount);
			Print("Wins Long          : " + longWins);
			Print("Losses Long        : " + (longCount - longWins));
			Print("Winrate Long       : " + (longCount > 0 ? (100.0 * longWins / longCount).ToString("F1") : "0") + "%");
			Print("PnL Long           : " + longPnL.ToString("F2") + " $");
			Print("");
			Print("--- SHORT ---");
			Print("Trades Short       : " + shortCount);
			Print("Wins Short         : " + shortWins);
			Print("Losses Short       : " + (shortCount - shortWins));
			Print("Winrate Short      : " + (shortCount > 0 ? (100.0 * shortWins / shortCount).ToString("F1") : "0") + "%");
			Print("PnL Short          : " + shortPnL.ToString("F2") + " $");
			Print("");
			Print("--- GLOBAL ---");
			Print("PnL Total          : " + totalPnL.ToString("F2") + " $");
			Print("Winrate Global     : " + (totalCount > 0 ? (100.0 * totalWins / totalCount).ToString("F1") : "0") + "%");
			Print("Avg Win            : " + avgWin.ToString("F2") + " $");
			Print("Avg Loss           : " + avgLoss.ToString("F2") + " $");
			Print("Profit Factor      : " + (totalLosses > 0 && avgLoss != 0 ? (all.WinningTrades.TradesPerformance.Currency.CumProfit / Math.Abs(all.LosingTrades.TradesPerformance.Currency.CumProfit)).ToString("F2") : "N/A"));

			// Drawdown
			double maxDD = 0, peak = 0, cumPnL = 0;
			DateTime ddStart = DateTime.MinValue, ddEnd = DateTime.MinValue;
			DateTime currentDDStart = DateTime.MinValue;
			int maxUnderwaterDays = 0;
			DateTime uwStart = DateTime.MinValue;

			for (int t = 0; t < all.Count; t++)
			{
				cumPnL += all[t].ProfitCurrency;
				if (cumPnL > peak)
				{
					peak = cumPnL;
					currentDDStart = all[t].Exit.Time;
					if (uwStart != DateTime.MinValue)
					{
						int uwDays = (int)(all[t].Exit.Time - uwStart).TotalDays;
						if (uwDays > maxUnderwaterDays) maxUnderwaterDays = uwDays;
					}
					uwStart = DateTime.MinValue;
				}
				else
				{
					if (uwStart == DateTime.MinValue) uwStart = all[t].Exit.Time;
					double dd = peak - cumPnL;
					if (dd > maxDD)
					{
						maxDD = dd;
						ddStart = currentDDStart;
						ddEnd = all[t].Exit.Time;
					}
				}
			}
			if (uwStart != DateTime.MinValue && all.Count > 0)
			{
				int uwDays = (int)(all[all.Count - 1].Exit.Time - uwStart).TotalDays;
				if (uwDays > maxUnderwaterDays) maxUnderwaterDays = uwDays;
			}

			Print("");
			Print("--- DRAWDOWN ---");
			Print("Max Drawdown       : " + maxDD.ToString("F2") + " $");
			Print("Max Time Underwater: " + maxUnderwaterDays + " jours (" + (maxUnderwaterDays / 30.0).ToString("F1") + " mois)");
			if (ddStart != DateTime.MinValue)
				Print("  Periode          : " + ddStart.ToString("dd/MM/yyyy") + " -> " + ddEnd.ToString("dd/MM/yyyy"));

			// PnL mensuel
			var monthlyPnL = new SortedDictionary<string, double>();
			for (int t = 0; t < all.Count; t++)
			{
				string key = all[t].Exit.Time.ToString("yyyy-MM");
				if (!monthlyPnL.ContainsKey(key)) monthlyPnL[key] = 0;
				monthlyPnL[key] += all[t].ProfitCurrency;
			}

			int maxConsecLoss = 0, curConsecLoss = 0;
			string consecStart = "", consecEnd = "", curStart = "";
			foreach (var kv in monthlyPnL)
			{
				if (kv.Value < 0)
				{
					if (curConsecLoss == 0) curStart = kv.Key;
					curConsecLoss++;
					if (curConsecLoss > maxConsecLoss)
					{
						maxConsecLoss = curConsecLoss;
						consecStart = curStart;
						consecEnd = kv.Key;
					}
				}
				else
					curConsecLoss = 0;
			}
			Print("Mois perdants consec: " + maxConsecLoss + " mois");
			if (maxConsecLoss > 0)
				Print("  Periode          : " + consecStart + " -> " + consecEnd);

			Print("");
			Print("--- PNL MENSUEL ---");
			foreach (var kv in monthlyPnL)
			{
				string marker = kv.Value < 0 ? " ***" : "";
				Print("  " + kv.Key + " : " + kv.Value.ToString("F2") + " $" + marker);
			}

			// PnL hebdomadaire
			var weeklyPnL = new SortedDictionary<string, double>();
			var cal = System.Globalization.CultureInfo.InvariantCulture.Calendar;
			for (int t = 0; t < all.Count; t++)
			{
				DateTime d = all[t].Exit.Time;
				int week = cal.GetWeekOfYear(d, System.Globalization.CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);
				string key = d.Year + "-W" + week.ToString("D2");
				if (!weeklyPnL.ContainsKey(key)) weeklyPnL[key] = 0;
				weeklyPnL[key] += all[t].ProfitCurrency;
			}

			Print("");
			Print("--- PNL HEBDO ---");
			foreach (var kv in weeklyPnL)
			{
				string marker = kv.Value < 0 ? " ***" : "";
				Print("  " + kv.Key + " : " + kv.Value.ToString("F2") + " $" + marker);
			}

			Print("========================================");
		}

		#endregion

		#region Properties

		// Bollinger Bands
		[NinjaScriptProperty]
		[Display(Name = "Activer Bollinger", Description = "Utiliser les Bollinger Bands comme signal d'entree.",
			Order = 0, GroupName = "1. Bollinger Bands")]
		public bool EnableBollinger { get; set; }

		[NinjaScriptProperty]
		[Range(5, 100)]
		[Display(Name = "Periode Bollinger", Description = "Periode de la moyenne mobile des Bollinger Bands (defaut: 20).",
			Order = 1, GroupName = "1. Bollinger Bands")]
		public int BollingerPeriod { get; set; }

		[NinjaScriptProperty]
		[Range(0.5, 5.0)]
		[Display(Name = "Ecart-Type", Description = "Nombre d'ecarts-types pour les bandes (defaut: 2.0).",
			Order = 2, GroupName = "1. Bollinger Bands")]
		public double BollingerStdDev { get; set; }

		// Keltner Channel
		[NinjaScriptProperty]
		[Display(Name = "Activer Keltner", Description = "Utiliser le Keltner Channel comme signal d'entree.",
			Order = 0, GroupName = "1.5 Keltner Channel")]
		public bool EnableKeltner { get; set; }

		[NinjaScriptProperty]
		[Range(5, 100)]
		[Display(Name = "Periode Keltner", Description = "Periode de l'EMA du Keltner Channel (defaut: 20).",
			Order = 1, GroupName = "1.5 Keltner Channel")]
		public int KeltnerPeriod { get; set; }

		[NinjaScriptProperty]
		[Range(0.5, 5.0)]
		[Display(Name = "Multiplicateur ATR", Description = "Multiplicateur ATR pour la largeur du canal (defaut: 1.5).",
			Order = 2, GroupName = "1.5 Keltner Channel")]
		public double KeltnerATRMultiplier { get; set; }

		// Z-Score
		[NinjaScriptProperty]
		[Display(Name = "Activer Z-Score", Description = "Utiliser le Z-Score pour detecter les extremes statistiques.",
			Order = 0, GroupName = "1.6 Z-Score")]
		public bool EnableZScore { get; set; }

		[NinjaScriptProperty]
		[Range(5, 100)]
		[Display(Name = "Periode Z-Score", Description = "Periode pour le calcul de la moyenne et de l'ecart-type (defaut: 20).",
			Order = 1, GroupName = "1.6 Z-Score")]
		public int ZScorePeriod { get; set; }

		[NinjaScriptProperty]
		[Range(0.5, 5.0)]
		[Display(Name = "Seuil Z-Score", Description = "Seuil en ecarts-types pour declencher un signal (defaut: 2.0). Long si Z < -seuil, Short si Z > +seuil.",
			Order = 2, GroupName = "1.6 Z-Score")]
		public double ZScoreThreshold { get; set; }

		// RSI
		[NinjaScriptProperty]
		[Display(Name = "Activer RSI", Description = "Utiliser le RSI comme confirmation d'entree.",
			Order = 0, GroupName = "2. RSI")]
		public bool EnableRSI { get; set; }

		[NinjaScriptProperty]
		[Range(5, 50)]
		[Display(Name = "Periode RSI", Description = "Periode du RSI (defaut: 14).",
			Order = 1, GroupName = "2. RSI")]
		public int RSIPeriod { get; set; }

		[NinjaScriptProperty]
		[Range(5, 50)]
		[Display(Name = "Oversold", Description = "Seuil RSI pour zone de survente (defaut: 30). Long si RSI < ce seuil.",
			Order = 2, GroupName = "2. RSI")]
		public int RSIOversold { get; set; }

		[NinjaScriptProperty]
		[Range(50, 95)]
		[Display(Name = "Overbought", Description = "Seuil RSI pour zone de surachat (defaut: 70). Short si RSI > ce seuil.",
			Order = 3, GroupName = "2. RSI")]
		public int RSIOverbought { get; set; }

		// ADX
		[NinjaScriptProperty]
		[Display(Name = "Activer Filtre ADX", Description = "Ne trader que si ADX < seuil (marche en range).",
			Order = 0, GroupName = "3. Filtre ADX")]
		public bool EnableADXFilter { get; set; }

		[NinjaScriptProperty]
		[Range(0, 50)]
		[Display(Name = "ADX Maximum", Description = "Seuil ADX maximum pour autoriser un trade (defaut: 20). ADX > 20 = tendance, pas de trade.",
			Order = 1, GroupName = "3. Filtre ADX")]
		public int ADXMaximum { get; set; }

		[NinjaScriptProperty]
		[Range(5, 50)]
		[Display(Name = "Periode ADX", Description = "Periode de l'ADX (defaut: 14).",
			Order = 2, GroupName = "3. Filtre ADX")]
		public int ADXPeriod { get; set; }

		// Sorties
		[NinjaScriptProperty]
		[Range(0, 1)]
		[Display(Name = "Mode TP", Description = "0 = Bollinger Middle (retour a la moyenne), 1 = % fixe.",
			Order = 0, GroupName = "4. Sorties")]
		public int TPMode { get; set; }

		[NinjaScriptProperty]
		[Range(0.1, 20)]
		[Display(Name = "TP Fixe (%)", Description = "Take Profit en % si Mode TP = 1 (defaut: 1.0%).",
			Order = 1, GroupName = "4. Sorties")]
		public double TPFixedPct { get; set; }

		[NinjaScriptProperty]
		[Range(0, 20)]
		[Display(Name = "Stop Loss (%)", Description = "Stop Loss en % du prix d'entree (0 = desactive). Defaut: 2%.",
			Order = 2, GroupName = "4. Sorties")]
		public double SLPct { get; set; }

		[NinjaScriptProperty]
		[Range(0, 336)]
		[Display(Name = "Duree Max Trade (h)", Description = "Duree maximum d'un trade en heures (0 = illimite). Defaut: 72h.",
			Order = 3, GroupName = "4. Sorties")]
		public int MaxTradeDurationH { get; set; }

		// Jours
		[NinjaScriptProperty]
		[Display(Name = "Lundi", Order = 1, GroupName = "5. Jours de Trading")]
		public bool TradeLundi { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Mardi", Order = 2, GroupName = "5. Jours de Trading")]
		public bool TradeMardi { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Mercredi", Order = 3, GroupName = "5. Jours de Trading")]
		public bool TradeMercredi { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Jeudi", Order = 4, GroupName = "5. Jours de Trading")]
		public bool TradeJeudi { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Vendredi", Order = 5, GroupName = "5. Jours de Trading")]
		public bool TradeVendredi { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Samedi", Order = 6, GroupName = "5. Jours de Trading")]
		public bool TradeSamedi { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Dimanche", Order = 7, GroupName = "5. Jours de Trading")]
		public bool TradeDimanche { get; set; }

		#endregion
	}
}
