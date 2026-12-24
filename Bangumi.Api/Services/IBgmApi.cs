using Bangumi.Api.Models;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Bangumi.Api.Services
{
    public interface IBgmApi
    {
        Task<User> User();
        Task<User> User(int userId);
        Task<User> User(string userId);
        Task<List<UserFriend>> UserFriends(string userId);
        Task<List<UserMonoItem>> UserMono(string userId, bool isCharacter, int page = 1);
        Task<List<UserBlogEntry>> UserBlogs(string username, int page = 1);
        Task<UserBlogDetail> UserBlog(int blogId, bool useWebsiteSession = false);
        Task<bool> ReplyToBlog(int blogId, string content, string formHash, BlogReplyEntry reply = null);
        Task<bool> LikeBlogReply(int blogId, string mainId, string relatedId, int likeType, string value, string formHash);
        Task<List<Watching>> Watching();
        Task<RankingPageData> Ranking(SubjectType type, string sort, int page, string category = null, int? year = null, int? month = null);
        Task<TagIndexPageData> TagIndex(SubjectType type, int page, string filter = null);
        Task<RankingPageData> TagSubjects(SubjectType type, string tag, string sort, int page);
        Task<CollectionE> Collections(SubjectType subjectType);
        Task<CollectionE> Collections(SubjectType subjectType, bool refresh);
        Task<Collection> Collections(SubjectType subjectType, CollectionStatusType status, int offset, int limit);
        Task<Collection> Collections(string username, SubjectType subjectType, CollectionStatusType status, int offset, int limit);
        Task<UserProfileHtml> UserProfile(string username);
        Task<List<PublicTimelineEntry>> PublicTimeline(PublicTimelineScope scope = PublicTimelineScope.All, int page = 1);
        Task<List<PublicTimelineEntry>> UserTimeline(string username, int page = 1);
        Task<bool> CreateTimelineSay(string content);
        Task<bool> DeleteTimeline(PublicTimelineEntry entry);
        Task<string> GetBlogReplyEdit(int blogId, BlogReplyEntry reply);
        Task<bool> EditBlogReply(int blogId, BlogReplyEntry reply, string content, string formHash);
        Task<bool> DeleteBlogReply(int blogId, BlogReplyEntry reply);
        Task<List<PublicTimelineReply>> TimelineReplies(PublicTimelineEntry entry);
        Task<TimelineStatusDetail> TimelineStatus(string url, bool useWebsiteSession);
        Task<bool> ReplyToTimeline(PublicTimelineEntry entry, string content);
        Task<bool> ReplyToTimeline(PublicTimelineEntry entry, string content, PublicTimelineReply replyTo);
        Task<bool> LikeTimeline(PublicTimelineEntry entry, string value);
        Task<bool> LikeTimeline(PublicTimelineReaction reaction);
        Task<SubjectLarge> Subject(string subjectId);
        Task<SubjectLarge> SubjectCore(string subjectId);
        Task<SubjectLarge> SubjectCoreWithFallback(string subjectId);
        Task<List<Episode>> SubjectEpisodes(string subjectId, CancellationToken cancellationToken = default(CancellationToken));
        long UserDataReadVersion { get; }
        void StoreSubject(string subjectId, SubjectLarge subject);
        void StoreProgress(string subjectId, Progress progress);
        void StoreStatus(string subjectId, CollectionStatusE status);
        Task<List<SubjectRelation>> SubjectRelations(string subjectId);
        Task<List<Character>> SubjectCharacters(string subjectId);
        Task<List<Person>> SubjectStaff(string subjectId);
        Task<List<Blog>> SubjectReviews(string subjectId, int page = 1);
        Task<List<Blog>> SubjectBlogPreview(string subjectId);
        Task<MonoDetail> MonoDetail(int id, bool isCharacter);
        Task<List<MonoRelatedSubject>> MonoSubjects(int id, bool isCharacter);
        Task<MonoSubjectPage> MonoSubjectsWithFallback(int id, bool isCharacter);
        Task<MonoSubjectPage> MonoWebsiteSubjectsPage(int id, int page);
        Task<List<MonoRelatedPerson>> MonoPeople(int id, bool isCharacter);
        Task<List<MonoComment>> MonoComments(int id, bool isCharacter);
        Task<string> GetMonoCommentEdit(int id, bool isCharacter, MonoComment comment);
        Task<bool> EditMonoComment(int id, bool isCharacter, MonoComment comment, string content);
        Task<bool> DeleteMonoComment(int id, bool isCharacter, MonoComment comment);
        Task<bool> MonoIsCollected(int id, bool isCharacter);
        Task<bool> SetMonoCollected(int id, bool isCharacter, bool collected);
        Task<SubjectLarge> SubjectEp(string subjectId);
        Task<UserPrivacy> GetPrivacyAsync();
        Task<UserPrivacy> UpdateShowNsfwSubjectAsync(bool enabled);
        Task<CollectionStatusE> Status(string subjectId, bool updateCache = true, CancellationToken cancellationToken = default(CancellationToken));
        Task<List<SubjectTag>> SubjectTags(string subjectId);
        Task<List<SubjectTag>> UserTags(string subjectId, SubjectType subjectType);
        Task<Dictionary<string, CollectionStatus>> Status(IEnumerable<string> subjectIds);
        Task<Progress> Progress(string subject_id, bool updateCache = true, CancellationToken cancellationToken = default(CancellationToken));
        Task<List<Calendar>> Calendar();
        Task<CollectionStatusE> UpdateStatus(string subjectId, 
            CollectionStatusType collectionStatusEnum, string comment = null,
            string rating = null, string privacy = null, string tags = null);
        Task<bool> DeleteStatus(string subjectId);
        Task<bool> UpdateProgress(string ep, EpStatusType status);
        Task<bool> UpdateProgressBatch(int ep, string ep_id);
        Task<bool> UpdateBookProgress(string subjectId, string watched_eps, string watched_vols);
        Task<SearchResult> Search(string keyWord, string type, int start, int max_results);
        Task<WebsiteSearchPage> SearchWebsite(string keyword, int page);
    }
}
