using Bangumi.Api;
using Bangumi.Api.Common;
using Bangumi.Api.Models;
using Bangumi.Common;
using Bangumi.Controls;
using Bangumi.Helper;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace Bangumi.ViewModels
{
    public class CalendarViewModel : ViewModelBase
    {
        public CalendarViewModel()
        {
            IsLoading = false;
        }

        public ObservableCollection<Calendar> CalendarCollection { get; private set; } = new ObservableCollection<Calendar>();
        public ObservableCollection<SubjectForCalendar> TodayItems { get; } = new ObservableCollection<SubjectForCalendar>();

        private bool _isLoading;
        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                Set(ref _isLoading, value);
                MainPage.RootPage.PageStatusChanged();
            }
        }

        /// <summary>
        /// 显示时间表。
        /// </summary>
        public async Task PopulateCalendarAsync()
        {
            if (NetworkHelper.IsOffline)
            {
                return;
            }
            try
            {
                IsLoading = true;
                var calendar = await BangumiApi.BgmApi.Calendar();
                if (!calendar.SequenceEqualExT(CalendarCollection.OrderBy(b => b.Weekday.Id).ToList()))
                {
                    ProcessTimeLine(calendar);
                }
                UpdateTodayItems();
            }
            catch (Exception e)
            {
                NotificationHelper.Notify("获取时间表失败！\n" + e.Message.Replace("\r\n\r\n", "\r\n").TrimEnd('\n').TrimEnd('\r'),
                                          NotifyType.Error);
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Calendar.Load] FAILED type={e.GetType().Name}");
            }
            finally
            {
                IsLoading = false;
            }
        }

        public void PopulateCalendarFromCache()
        {
            var cache = BangumiApi.BgmCache.Calendar();
            if (!cache.SequenceEqualExT(CalendarCollection.OrderBy(b => b.Weekday.Id).ToList()))
            {
                ProcessTimeLine(cache);
            }
            UpdateTodayItems();
        }

        public void UpdateTodayItems()
        {
            var today = CalendarCollection.FirstOrDefault(item => item.Weekday?.Id == GetDayOfWeek());
            CollectionHelper.Differ(TodayItems, today?.Items ?? new List<SubjectForCalendar>());
        }

        /// <summary>
        /// 处理时间表顺序
        /// </summary>
        private void ProcessTimeLine(List<Calendar> timeLines)
        {
            int day = GetDayOfWeek();
            //清空原数据
            CalendarCollection.Clear();
            foreach (var item in timeLines)
            {
                if (item.Weekday.Id < day)
                {
                    CalendarCollection.Add(item);
                }
                else
                {
                    CalendarCollection.Insert(CalendarCollection.Count + 1 - day, item);
                }
            }
        }

        /// <summary>
        /// 获取当天星期几
        /// </summary>
        private int GetDayOfWeek()
        {
            return DateTime.Today.DayOfWeek switch
            {
                DayOfWeek.Monday => 1,
                DayOfWeek.Tuesday => 2,
                DayOfWeek.Wednesday => 3,
                DayOfWeek.Thursday => 4,
                DayOfWeek.Friday => 5,
                DayOfWeek.Saturday => 6,
                DayOfWeek.Sunday => 7,
                _ => throw new Exception("No such day.")
            };
        }


    }
}
