using Bangumi.Api.Models;
using System.Collections.Generic;
using System.Linq;
using Bangumi.Common;
using System;

namespace Bangumi.ViewModels
{
    public class DetailViewModel : ViewModelBase
    {
        public string CharactersStatus { get; set; } = "正在加载角色资料…";
        public string StaffStatus { get; set; } = "正在加载演职资料…";
        public string BlogsStatus { get; set; } = "正在加载评论…";
        public bool CharactersFailed => CharactersStatus.StartsWith("角色资料加载失败", StringComparison.Ordinal);
        public bool StaffFailed => StaffStatus.StartsWith("演职资料加载失败", StringComparison.Ordinal);
        public bool BlogsFailed => BlogsStatus.StartsWith("评论加载失败", StringComparison.Ordinal);
        public Action<string> RetrySection { get; set; }
        public Action CancelPendingLoads { get; set; }
        public Action ResumeLoads { get; set; }
        public void NotifyChanged() => OnPropertyChanged(string.Empty);
        public string SubjectId { get; set; }
        public List<Character> CharacterPreview => Characters?.Take(5).ToList();
        public List<Person> StaffPreview => Staffs?.Take(5).ToList();
        public List<Blog> BlogPreview => Blogs?.Take(5).ToList();
        public string Name { get; set; }
        public string NameCn { get; set; }
        public string Info { get; set; }
        public string Summary { get; set; }
        public List<SubjectTag> Tags { get; set; }
        // 角色资料
        public List<Character> Characters { get; set; }
        // 演职资料
        public List<Person> Staffs { get; set; }
        // 评论
        public List<Blog> Blogs { get; set; }
        // 讨论版
        public List<Topic> Topics { get; set; }

        /// <summary>
        /// 将演员列表转为string
        /// </summary>
        /// <param name="actors"></param>
        /// <returns></returns>
        public static string ActorListToString(List<Actor> actors)
        {
            if (actors != null && actors.Count != 0)
            {
                return "CV：" + string.Join('、', actors.Select(a => a.Name));
            }
            return string.Empty;
        }

        /// <summary>
        /// 将职责列表转为string
        /// </summary>
        /// <param name="jobs"></param>
        /// <returns></returns>
        public static string JobListToString(List<string> jobs)
        {
            if (jobs != null && jobs.Count != 0)
            {
                return string.Join('、', jobs);
            }
            return string.Empty;
        }

    }
}
