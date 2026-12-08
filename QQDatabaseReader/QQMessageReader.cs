using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Google.Protobuf;
using QQDatabaseReader.Sqlite;
using QQDatabaseReader.Database;

namespace QQDatabaseReader;

public class QQGroupInfoReader : IQQDatabase
{
    public QQGroupInfoDbContext DbContext { get; private set; } = null!;

    public DatabaseSchema Schema { get; private set; } = null!;

    public RawDatabase RawDatabase { get; }
    public QQDatabaseType DatabaseType => QQDatabaseType.GroupInfo;
    public string DatabaseFilePath => RawDatabase.DatabaseFilePath;

    public QQGroupInfoReader(string databaseFilePath, bool useVFS = false)
    {
        RawDatabase = new(databaseFilePath, useVFS);
    }

    public QQGroupInfoReader(string databaseFilePath, string cipherPassword, HashAlgorithmName? cipherKdfAlgorithm = null, HashAlgorithmName? cipherHmacAlgorithm = null, int cipherPageSize = 4096, int cipherKdfIter = 4000, bool useVFS = true)
    {
        RawDatabase = new(databaseFilePath, cipherPassword, cipherKdfAlgorithm, cipherHmacAlgorithm, cipherPageSize, cipherKdfIter, useVFS);
    }

    public void Initialize()
    {
        try
        {
            RawDatabase.Initialize();
            Schema = DatabaseSchema.Read(RawDatabase.Database);
            var connection = new QQNTDbConnection(RawDatabase.Database, RawDatabase.DatabaseFilePath);
            var optionsBuilder = new DbContextOptionsBuilder<QQGroupInfoDbContext>();
            optionsBuilder.UseSqlite(connection).UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking).UseSchemaMappedModel();
            DbContext = new QQGroupInfoDbContext(optionsBuilder.Options, Schema);
        }
        catch
        {
            DbContext?.Dispose();
            RawDatabase.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        DbContext?.Dispose();
        RawDatabase.Dispose();
    }
}

public partial class QQMessageReader : IQQDatabase
{
    private const int MaxForwardedMessageDepth = 8;

    public QQMessageDbContext DbContext { get; private set; } = null!;

    public DatabaseSchema Schema { get; private set; } = null!;

    /// <summary>
    /// nt_uid 换 QQ 号, 查不到返回 0. 旧版 QQNT 消息表没有 QQ 号列, 靠它补 (一般是 <see cref="QQProfileInfoReader.FindUinByUid"/>)
    /// </summary>
    public Func<string, long>? UinResolver { get; set; }

    public RawDatabase RawDatabase { get; init; }
    public QQDatabaseType DatabaseType => QQDatabaseType.Message;

    public string DatabaseFilePath => RawDatabase.DatabaseFilePath;

    public QQMessageReader(string databaseFilePath, bool useVFS = false)
    {
        RawDatabase = new(databaseFilePath, useVFS);
    }

    public QQMessageReader(string databaseFilePath, string cipherPassword, HashAlgorithmName? cipherKdfAlgorithm = null, HashAlgorithmName? cipherHmacAlgorithm = null, int cipherPageSize = 4096, int cipherKdfIter = 4000, bool useVFS = true)
    {
        RawDatabase = new(databaseFilePath, cipherPassword, cipherKdfAlgorithm, cipherHmacAlgorithm, cipherPageSize, cipherKdfIter, useVFS);
    }

    public void Initialize()
    {
        try
        {
            RawDatabase.Initialize();
            Schema = DatabaseSchema.Read(RawDatabase.Database);
            QQNtUinFunction.Register(RawDatabase.Database, () => UinResolver);
            var connection = new QQNTDbConnection(RawDatabase.Database, RawDatabase.DatabaseFilePath);
            var optionsBuilder = new DbContextOptionsBuilder<QQMessageDbContext>();
            optionsBuilder.UseSqlite(connection).UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking).UseSchemaMappedModel();
            DbContext = new QQMessageDbContext(optionsBuilder.Options, Schema);
        }
        catch
        {
            DbContext?.Dispose();
            RawDatabase.Dispose();
            throw;
        }
    }


    /// <summary>
    /// 本人 (库所属账号) 的 nt_uid: 先看最近联系人表, 再抽样私聊消息; 认不出返回 null.
    /// 消息的 <see cref="GroupMessage.SenderUid"/> 等于它就是本人发的
    /// </summary>
    public string? ResolveSelfUid() => QQNtSelfUidResolver.Resolve(RawDatabase.Database, Schema);

    /// <summary>QQ 号换 nt_uid (nt_uid_mapping_table, 新版 QQNT 才有 QQ 号列); 查不到或不唯一返回 null</summary>
    public string? FindUidByUin(long uin) => QQNtSelfUidResolver.FindUidByUin(RawDatabase.Database, Schema, uin);

    public void Dispose()
    {
        DbContext?.Dispose();
        RawDatabase.Dispose();
    }

}

public class QQAndroidMessageReader : IQQDatabase
{
    public QQAndroidMessageDbContext DbContext { get; private set; } = null!;

    public DatabaseSchema Schema { get; private set; } = null!;

    /// <inheritdoc cref="QQMessageReader.UinResolver"/>
    public Func<string, long>? UinResolver { get; set; }

    public RawDatabase RawDatabase { get; init; }
    public QQDatabaseType DatabaseType => QQDatabaseType.AndroidMessage;

    public string DatabaseFilePath => RawDatabase.DatabaseFilePath;

    public QQAndroidMessageReader(string databaseFilePath, bool useVFS = false)
    {
        RawDatabase = new(databaseFilePath, useVFS);
    }

    public QQAndroidMessageReader(
        string databaseFilePath,
        string cipherPassword,
        HashAlgorithmName? cipherKdfAlgorithm = null,
        HashAlgorithmName? cipherHmacAlgorithm = null,
        int cipherPageSize = 4096,
        int cipherKdfIter = 4000,
        bool useVFS = true)
    {
        RawDatabase = new(databaseFilePath, cipherPassword, cipherKdfAlgorithm, cipherHmacAlgorithm, cipherPageSize, cipherKdfIter, useVFS);
    }

    public void Initialize()
    {
        try
        {
            RawDatabase.Initialize();
            Schema = DatabaseSchema.Read(RawDatabase.Database);
            QQNtUinFunction.Register(RawDatabase.Database, () => UinResolver);
            var connection = new QQNTDbConnection(RawDatabase.Database, RawDatabase.DatabaseFilePath);
            var optionsBuilder = new DbContextOptionsBuilder<QQAndroidMessageDbContext>();
            optionsBuilder.UseSqlite(connection).UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking).UseSchemaMappedModel();
            DbContext = new QQAndroidMessageDbContext(optionsBuilder.Options, Schema);
        }
        catch
        {
            DbContext?.Dispose();
            RawDatabase.Dispose();
            throw;
        }
    }

    /// <inheritdoc cref="QQMessageReader.ResolveSelfUid"/>
    public string? ResolveSelfUid() => QQNtSelfUidResolver.Resolve(RawDatabase.Database, Schema);

    /// <inheritdoc cref="QQMessageReader.FindUidByUin"/>
    public string? FindUidByUin(long uin) => QQNtSelfUidResolver.FindUidByUin(RawDatabase.Database, Schema, uin);

    public void Dispose()
    {
        DbContext?.Dispose();
        RawDatabase.Dispose();
    }
}

public partial class QQMessageReader
{
    public static QQMessageContent ParseMessage(byte[] protobufMessage)
    {
        QQMessageSegment? firstMessage = null;
        List<QQMessageSegment>? messages = null;
        var position = 0;

        while (position < protobufMessage.Length)
        {
            if (!TryReadVarint32(protobufMessage, ref position, out var tag))
                break;

            int key = WireFormat.GetTagFieldNumber(tag);

            if (key != 40800 || WireFormat.GetTagWireType(tag) != WireFormat.WireType.LengthDelimited)
                break;

            if (!TryReadVarint32(protobufMessage, ref position, out var segmentLength))
                break;

            var remaining = protobufMessage.Length - position;
            var safeLength = segmentLength <= remaining ? (int)segmentLength : Math.Max(0, remaining);
            if (safeLength == 0)
                break;

            var currentMessage = ParseMessageSegment(protobufMessage.AsSpan(position, safeLength).ToArray());
            position += safeLength;

            if (firstMessage == null)
            {
                firstMessage = currentMessage;
            }
            else if (messages == null)
            {
                messages = [firstMessage, currentMessage];
            }
            else
            {
                messages.Add(currentMessage);
            }
        }

        if (firstMessage is null)
            throw new Exception("消息解析失败");

        if (messages is null)
        {
            return new QQMessageContent(firstMessage);
        }
        else
        {
            return new QQMessageContent(messages);
        }
        //return new QQMessage()
        //{
        //    Content = message,
        //};
    }

    private static bool TryReadVarint32(ReadOnlySpan<byte> data, ref int position, out uint value)
    {
        value = 0;
        var result = 0u;
        var shift = 0;

        while (position < data.Length && shift < 32)
        {
            var current = data[position++];
            result |= (uint)(current & 0x7F) << shift;
            if ((current & 0x80) == 0)
            {
                value = result;
                return true;
            }

            shift += 7;
        }

        return false;
    }

    public static QQMessageSegment ParseMessageSegment(byte[] segmentMessage)
    {
        var currentMessage = new QQMessageSegment();
        var input = new CodedInputStream(segmentMessage);

        while (!input.IsAtEnd)
        {
            uint tag;
            try
            {
                tag = input.ReadTag();
            }
            catch (Exception ex)
            {
                currentMessage.ParseError = ex.Message;
                break;
            }

            if (tag == 0)
                break;

            var key = WireFormat.GetTagFieldNumber(tag);

            if (key == 45001) // 消息段 ID
            {
                currentMessage.Id = input.ReadInt64();
            }
            else if (key == 45002)
            {
                currentMessage.Type = (MessageSegmentType)input.ReadInt32();
            }
            else if (key == 45003)
            {
                currentMessage.FaceType = input.ReadInt32();
            }
            else if (key == 40020)
            {
                currentMessage.SenderUid = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 40021)
            {
                currentMessage.PeerUid = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 45101) // 消息文本
            {
                currentMessage.Text = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 45102)
            {
                currentMessage.TextElementType = input.ReadInt32();
            }
            else if (key == 45105)
            {
                currentMessage.MentionUid = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 45402)
            {
                currentMessage.ImageFileName = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 45405)
            {
                currentMessage.MediaFileSize = input.ReadInt64();
            }
            else if (key == 45406)
            {
                currentMessage.ImageMd5 = input.ReadBytes().ToByteArray();
            }
            else if (key == 45411)
            {
                currentMessage.ImageWidth = input.ReadInt32();
            }
            else if (key == 45412)
            {
                currentMessage.ImageHeight = input.ReadInt32();
            }
            else if (key == 45415)
            {
                currentMessage.VideoDurationMilliseconds = input.ReadInt32();
            }
            else if (key == 45422)
            {
                currentMessage.VideoCoverFileName = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 45503)
            {
                currentMessage.ImageRKey = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 45802)
            {
                currentMessage.ImageThumbnailPath = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 45803)
            {
                currentMessage.ImageLargePath = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 45804)
            {
                currentMessage.ImageOriginalPath = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 45812)
            {
                currentMessage.ImageLocalPath = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 45816)
            {
                currentMessage.ImageHost = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 45815)
            {
                currentMessage.AppendAltText(input.ReadBytes().ToStringUtf8());
            }
            else if (key == 49093)
            {
                currentMessage.AppendAltText(input.ReadBytes().ToStringUtf8());
            }
            else if (key == 47601)
            {
                currentMessage.FaceId = input.ReadInt32();
            }
            else if (key == 80810)
            {
                currentMessage.MarketFacePackageId = input.ReadInt32();
            }
            else if (key == 80900)
            {
                currentMessage.MarketFaceName = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 80903)
            {
                currentMessage.MarketFaceImageIdBytes = input.ReadBytes().ToByteArray();
            }
            else if (key == 80909)
            {
                currentMessage.MarketFaceWidth = input.ReadInt32();
            }
            else if (key == 80910)
            {
                currentMessage.MarketFaceHeight = input.ReadInt32();
            }
            else if (key == 47901)
            {
                currentMessage.AppJson = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 47902)
            {
                currentMessage.AppResid = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 47904)
            {
                currentMessage.AppUniseq = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 48601)
            {
                currentMessage.XmlResid = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 48602)
            {
                currentMessage.Xml = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 48603)
            {
                currentMessage.XmlFileName = input.ReadBytes().ToStringUtf8();
            }
            else if (key == 48210 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
            {
                ReadSystemHintParticipant(currentMessage, input.ReadBytes().ToByteArray());
            }
            else if (key == 48214 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
            {
                currentMessage.SystemHint ??= new QQSystemHintMessage();
                var xml = input.ReadBytes().ToStringUtf8();
                currentMessage.SystemHint.Xml = xml;
                ApplyXmlSystemHint(currentMessage, xml);
            }
            else if (key == 48217 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
            {
                ReadSystemHintProperty(currentMessage, input.ReadBytes().ToByteArray());
            }
            else if (IsRecallSystemHintField(currentMessage, key))
            {
                ReadRecallSystemHintField(currentMessage, key, tag, input);
            }
            else if (key == 48271 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
            {
                var json = input.ReadBytes().ToStringUtf8();
                currentMessage.SystemHint ??= new QQSystemHintMessage();
                currentMessage.SystemHint.Json = json;
                ApplyJsonSystemHint(currentMessage, json);
            }
            else if (key == 48541 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
            {
                var lengthPosition = input.Position;
                try
                {
                    ReadMuteSystemHintField(currentMessage, input.ReadBytes().ToByteArray());
                }
                catch (InvalidProtocolBufferException)
                {
                    if (TryReadTruncatedLengthDelimitedPayload(segmentMessage, lengthPosition, out var payload))
                    {
                        ReadMuteSystemHintField(currentMessage, payload);
                    }

                    break;
                }
            }
            else if (key is 48275 or 48501 or 48503 or 48504 or 48505 or 48506 or 48507 or 48508 or 48511)
            {
                ReadJoinGroupSystemHintField(currentMessage, key, tag, input);
            }
            else if (key is >= 47401 and <= 47499)
            {
                ReadReplyField(currentMessage, key, tag, input);
            }
            else
            {
                try
                {
                    input.SkipLastField();
                }
                catch (Exception ex)
                {
                    currentMessage.ParseError = ex.Message;
                }
            }
        }

        ApplyFileTransferSystemHint(currentMessage);
        return currentMessage;
    }

    private static void ApplyFileTransferSystemHint(QQMessageSegment segment)
    {
        if (segment.Type != MessageSegmentType.System ||
            string.IsNullOrWhiteSpace(segment.ImageFileName))
        {
            return;
        }

        var hint = segment.SystemHint ??= new QQSystemHintMessage();
        SetSystemHintPropertyIfMissing(hint, "display_text", $"对方已成功接收文件“{segment.ImageFileName.Trim()}”");
    }

    private static bool IsRecallSystemHintField(QQMessageSegment currentMessage, int key)
    {
        if (currentMessage.Type == MessageSegmentType.System &&
            key is >= 47702 and <= 47715)
        {
            return true;
        }

        return key is 49154 or 49155 &&
               string.Equals(currentMessage.SystemHint?.GetProperty("hint_type"), "recall", StringComparison.Ordinal);
    }

    private static void ReadRecallSystemHintField(
        QQMessageSegment currentMessage,
        int key,
        uint tag,
        CodedInputStream input)
    {
        var wireType = WireFormat.GetTagWireType(tag);
        var hint = currentMessage.SystemHint ??= new QQSystemHintMessage();
        hint.SetProperty("hint_type", "recall");

        try
        {
            switch (key)
            {
                case 47702 when wireType == WireFormat.WireType.Varint:
                    hint.SetProperty("recall_subtype", input.ReadUInt64().ToString());
                    break;
                case 47703 when wireType == WireFormat.WireType.LengthDelimited:
                    hint.SetProperty("recall_source_uid", input.ReadBytes().ToStringUtf8());
                    break;
                case 47704 when wireType == WireFormat.WireType.LengthDelimited:
                    hint.SetProperty("recall_target_uid", input.ReadBytes().ToStringUtf8());
                    break;
                case 47705 when wireType == WireFormat.WireType.LengthDelimited:
                    hint.SetProperty("recall_actor_name", input.ReadBytes().ToStringUtf8());
                    break;
                case 47706 when wireType == WireFormat.WireType.LengthDelimited:
                    SetSystemHintPropertyIfMissing(hint, "recalled_text", input.ReadBytes().ToStringUtf8());
                    break;
                case 47710 when wireType == WireFormat.WireType.LengthDelimited:
                {
                    var originalBytes = input.ReadBytes().ToByteArray();
                    hint.RecalledOriginalMessageContent = originalBytes;
                    SetSystemHintPropertyIfMissing(
                        hint,
                        "recalled_text",
                        TryCreateRecallPreviewText(originalBytes));
                    break;
                }
                case 47711 when wireType == WireFormat.WireType.Varint:
                    hint.SetProperty("recall_has_original", input.ReadUInt64().ToString());
                    break;
                case 47713 when wireType == WireFormat.WireType.LengthDelimited:
                    hint.SetProperty("recall_extra", input.ReadBytes().ToStringUtf8());
                    break;
                case 47714 when wireType == WireFormat.WireType.LengthDelimited:
                    SetSystemHintPropertyIfMissing(hint, "recall_actor_name", input.ReadBytes().ToStringUtf8());
                    break;
                case 47715 when wireType == WireFormat.WireType.LengthDelimited:
                    SetSystemHintPropertyIfMissing(hint, "recalled_text", input.ReadBytes().ToStringUtf8());
                    break;
                case 49154 when wireType == WireFormat.WireType.LengthDelimited:
                    hint.SetProperty("recall_flag", input.ReadBytes().ToStringUtf8());
                    break;
                case 49155 when wireType == WireFormat.WireType.Varint:
                    hint.SetProperty("recall_time", input.ReadUInt64().ToString());
                    break;
                default:
                    input.SkipLastField();
                    break;
            }

            ApplyRecallSystemHint(hint);
        }
        catch
        {
            // Keep fields decoded before an unknown/truncated recall payload.
        }
    }

    private static string? TryCreateRecallPreviewText(byte[] data)
    {
        try
        {
            var segment = ParseMessageSegment(data);
            var text = segment.GetDisplayText();
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
        catch
        {
        }

        try
        {
            var text = ParseMessage(data).GetText();
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
        catch
        {
            return null;
        }
    }

    private static void ApplyRecallSystemHint(QQSystemHintMessage hint)
    {
        var actorName = FirstNonEmpty(hint.GetProperty("recall_actor_name"));
        var actorUid = FirstNonEmpty(
            hint.GetProperty("recall_source_uid"),
            hint.GetProperty("recall_target_uid"));
        if (!string.IsNullOrWhiteSpace(actorName))
        {
            AddOrUpdateSystemHintParticipant(hint, new QQSystemHintParticipant(actorUid, actorName));
        }

        var recalledText = FirstNonEmpty(hint.RecalledMessageText);
        hint.SetProperty("action_str", "撤回了一条消息");
        if (!string.IsNullOrWhiteSpace(recalledText))
        {
            hint.SetProperty("source_name", recalledText);
            hint.SetProperty("source_is_user", "0");
            hint.SetProperty("single_actor", "1");
            hint.SetProperty("display_text", $"{recalledText}撤回了一条消息");
            return;
        }

        if (!string.IsNullOrWhiteSpace(actorName))
        {
            hint.SetProperty("source_name", actorName);
            hint.SetProperty("source_is_user", "1");
            hint.SetProperty("single_actor", "1");
            hint.SetProperty("display_text", $"{actorName}撤回了一条消息");
        }
    }

    private static void ReadJoinGroupSystemHintField(
        QQMessageSegment currentMessage,
        int key,
        uint tag,
        CodedInputStream input)
    {
        var wireType = WireFormat.GetTagWireType(tag);
        var hint = currentMessage.SystemHint ??= new QQSystemHintMessage();

        if (key is 48275 or 48501 or 48511 &&
            wireType == WireFormat.WireType.Varint)
        {
            hint.SetProperty(key switch
            {
                48275 => "join_group_subtype",
                48501 => "join_group_type",
                _ => "join_group_flag",
            }, input.ReadUInt64().ToString());

            ApplyJoinGroupSystemHint(currentMessage);
            return;
        }

        if (key is >= 48503 and <= 48508 &&
            wireType == WireFormat.WireType.LengthDelimited)
        {
            hint.SetProperty(key switch
            {
                48503 => "join_user_uid",
                48504 => "join_user_name",
                48505 => "join_user_display_name",
                48506 => "join_group_uid",
                48507 => "join_group_name",
                _ => "join_group_display_name",
            }, input.ReadBytes().ToStringUtf8());

            ApplyJoinGroupSystemHint(currentMessage);
            return;
        }

        TrySkipLastField(input);
    }

    private static void ApplyJoinGroupSystemHint(QQMessageSegment currentMessage)
    {
        var hint = currentMessage.SystemHint;
        if (hint is null)
            return;

        var userName = FirstNonEmpty(
            hint.GetProperty("join_user_display_name"),
            hint.GetProperty("join_user_name"));
        if (string.IsNullOrWhiteSpace(userName))
            return;

        var userUid = hint.GetProperty("join_user_uid") ?? string.Empty;
        var groupName = FirstNonEmpty(
            hint.GetProperty("join_group_display_name"),
            hint.GetProperty("join_group_name"));

        hint.Participants.Clear();
        hint.Participants.Add(new QQSystemHintParticipant(userUid, userName));
        hint.SetProperty("action_str", "加入了群聊。");
        hint.SetProperty("display_text", $"{userName}加入了群聊。");
        hint.SetProperty("single_actor", "1");
        if (!string.IsNullOrWhiteSpace(groupName))
        {
            hint.SetProperty("target_name", groupName);
        }
    }

    private static void ReadMuteSystemHintField(QQMessageSegment currentMessage, byte[] data)
    {
        var input = new CodedInputStream(data);
        QQSystemHintParticipant? admin = null;
        QQSystemHintParticipant? target = null;
        long durationSeconds = 0;

        try
        {
            while (!input.IsAtEnd)
            {
                var tag = input.ReadTag();
                if (tag == 0)
                    break;

                var key = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                if ((key == 48521 || key == 48522) &&
                    wireType == WireFormat.WireType.LengthDelimited)
                {
                    var participant = ReadMuteSystemHintParticipant(input.ReadBytes().ToByteArray());
                    if (key == 48521)
                        admin = participant;
                    else
                        target = participant;
                    continue;
                }

                if (key == 48532 && wireType == WireFormat.WireType.Varint)
                {
                    durationSeconds = input.ReadInt64();
                    continue;
                }

                if (!TrySkipLastField(input))
                    break;
            }
        }
        catch
        {
            // Keep any mute fields decoded before an unknown/truncated tail.
        }

        if (admin is null || target is null)
            return;

        var hint = currentMessage.SystemHint ??= new QQSystemHintMessage();
        hint.Participants.Clear();
        AddOrUpdateSystemHintParticipant(hint, target);
        AddOrUpdateSystemHintParticipant(hint, admin);
        var muteText = durationSeconds == 0
            ? "解除禁言"
            : $"禁言{FormatMuteDuration(durationSeconds)}";
        hint.SetProperty("action_str", "被管理员");
        hint.SetProperty("target_name", admin.Nickname);
        hint.SetProperty("suffix_str", muteText);
        hint.SetProperty("display_text", $"{target.Nickname}被管理员{admin.Nickname}{muteText}");
    }

    private static QQSystemHintParticipant ReadMuteSystemHintParticipant(byte[] data)
    {
        var input = new CodedInputStream(data);
        string? uid = null;
        string? nickname = null;

        try
        {
            while (!input.IsAtEnd)
            {
                var tag = input.ReadTag();
                if (tag == 0)
                    break;

                var key = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                if (key == 1000 && wireType == WireFormat.WireType.LengthDelimited)
                {
                    uid = input.ReadBytes().ToStringUtf8();
                    continue;
                }

                if (key == 20002 && wireType == WireFormat.WireType.LengthDelimited)
                {
                    nickname = input.ReadBytes().ToStringUtf8();
                    continue;
                }

                if (!TrySkipLastField(input))
                    break;
            }
        }
        catch
        {
            // Keep any participant fields decoded before an unknown/truncated tail.
        }

        return new QQSystemHintParticipant(
            NormalizeSystemHintText(uid),
            NormalizeSystemHintText(nickname));
    }

    private static string FormatMuteDuration(long seconds)
    {
        return seconds >= 60 && seconds % 60 == 0
            ? $"{seconds / 60}分钟"
            : $"{seconds}秒";
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            var normalized = NormalizeSystemHintText(value);
            if (!string.IsNullOrWhiteSpace(normalized))
                return normalized;
        }

        return string.Empty;
    }

    private static string NormalizeSystemHintText(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : value.Replace('\u00A0', ' ')
                .Replace("\u200B", string.Empty, StringComparison.Ordinal)
                .Replace("\u200C", string.Empty, StringComparison.Ordinal)
                .Replace("\u200D", string.Empty, StringComparison.Ordinal)
                .Replace("\uFEFF", string.Empty, StringComparison.Ordinal)
                .Trim();
    }

    private static void ReadSystemHintParticipant(QQMessageSegment currentMessage, byte[] data)
    {
        var input = new CodedInputStream(data);
        string? uid = null;
        string? nickname = null;

        try
        {
            while (!input.IsAtEnd)
            {
                var tag = input.ReadTag();
                if (tag == 0)
                    break;

                var key = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                if (key == 1005 && wireType == WireFormat.WireType.LengthDelimited)
                {
                    uid = input.ReadBytes().ToStringUtf8();
                    continue;
                }

                if (key == 1006 && wireType == WireFormat.WireType.LengthDelimited)
                {
                    nickname = input.ReadBytes().ToStringUtf8();
                    continue;
                }

                if (!TrySkipLastField(input))
                    break;
            }
        }
        catch
        {
            // Keep any participant fields decoded before an unknown/truncated tail.
        }

        uid = NormalizeSystemHintText(uid);
        nickname = NormalizeSystemHintText(nickname);
        if (string.IsNullOrWhiteSpace(uid) && string.IsNullOrWhiteSpace(nickname))
            return;

        currentMessage.SystemHint ??= new QQSystemHintMessage();
        AddOrUpdateSystemHintParticipant(
            currentMessage.SystemHint,
            new QQSystemHintParticipant(uid, nickname));
    }

    private static void ReadSystemHintProperty(QQMessageSegment currentMessage, byte[] data)
    {
        var input = new CodedInputStream(data);
        string? name = null;
        string? value = null;

        try
        {
            while (!input.IsAtEnd)
            {
                var tag = input.ReadTag();
                if (tag == 0)
                    break;

                var key = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                if (key == 1005 && wireType == WireFormat.WireType.LengthDelimited)
                {
                    name = input.ReadBytes().ToStringUtf8();
                    continue;
                }

                if (key == 1006 && wireType == WireFormat.WireType.LengthDelimited)
                {
                    value = input.ReadBytes().ToStringUtf8();
                    continue;
                }

                if (!TrySkipLastField(input))
                    break;
            }
        }
        catch
        {
            // Keep any key/value fields decoded before an unknown/truncated tail.
        }

        if (string.IsNullOrWhiteSpace(name))
            return;

        currentMessage.SystemHint ??= new QQSystemHintMessage();
        currentMessage.SystemHint.SetProperty(name, value ?? string.Empty);
    }

    private static void ApplyXmlSystemHint(QQMessageSegment currentMessage, string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return;

        try
        {
            var document = XDocument.Parse(xml);
            if (document.Root?.Name.LocalName != "gtip")
                return;

            var hint = currentMessage.SystemHint ??= new QQSystemHintMessage();
            var textParts = new List<string>();
            var displayParts = new List<string>();
            string? targetName = null;

            foreach (var element in document.Root.Elements())
            {
                switch (element.Name.LocalName)
                {
                    case "qq":
                    {
                        var uid = FirstNonEmpty(
                            GetXmlAttribute(element, "uin"),
                            GetXmlAttribute(element, "uid"),
                            GetXmlAttribute(element, "jp"));
                        var uin = NormalizeSystemHintText(GetXmlAttribute(element, "jp"));
                        var nickname = NormalizeSystemHintText(GetXmlAttribute(element, "nm"));
                        if (string.IsNullOrWhiteSpace(nickname))
                        {
                            nickname = NormalizeSystemHintText(hint.Participants
                                .FirstOrDefault(participant => string.Equals(participant.Uid, uid, StringComparison.Ordinal))
                                ?.Nickname);
                        }

                        AddOrUpdateSystemHintParticipant(
                            hint,
                            new QQSystemHintParticipant(NormalizeSystemHintText(uid), nickname));

                        if (!string.IsNullOrWhiteSpace(uin))
                        {
                            var participantIndex = hint.Participants.FindIndex(participant =>
                                string.Equals(participant.Uid, uid, StringComparison.Ordinal));
                            if (participantIndex >= 0)
                            {
                                SetSystemHintPropertyIfMissing(hint, $"uin_str{participantIndex + 1}", uin);
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(nickname))
                        {
                            displayParts.Add(nickname);
                        }

                        break;
                    }
                    case "nor":
                    {
                        var text = NormalizeSystemHintText(GetXmlAttribute(element, "txt"));
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            textParts.Add(text);
                            displayParts.Add(text);
                        }

                        break;
                    }
                    case "url":
                    {
                        var text = NormalizeSystemHintText(GetXmlAttribute(element, "txt"));
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            targetName = text;
                            displayParts.Add(targetName);
                        }

                        SetSystemHintPropertyIfMissing(hint, "msg_seq", GetXmlAttribute(element, "msgseq"));
                        break;
                    }
                    case "face":
                    {
                        var faceId = GetXmlAttribute(element, "id");
                        SetSystemHintPropertyIfMissing(hint, "face_type", GetXmlAttribute(element, "type"));
                        SetSystemHintPropertyIfMissing(hint, "face_id", faceId);
                        if (!string.IsNullOrWhiteSpace(faceId))
                        {
                            displayParts.Add($"[QQ表情:{faceId.Trim()}]");
                        }

                        break;
                    }
                }
            }

            if (textParts.Count > 0)
            {
                SetSystemHintPropertyIfMissing(hint, "action_str", textParts[0]);
            }

            SetSystemHintPropertyIfMissing(hint, "target_name", targetName);
            if (displayParts.Count > 0)
            {
                SetSystemHintPropertyIfMissing(hint, "display_text", NormalizeSystemHintText(string.Concat(displayParts)));
            }
        }
        catch
        {
            // Keep the raw XML; some system hints are not strict XML.
        }
    }

    private static string? GetXmlAttribute(XElement element, string name)
    {
        return element.Attribute(name)?.Value;
    }

    private static void ApplyJsonSystemHint(QQMessageSegment currentMessage, string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return;

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("items", out var items) ||
                items.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            var hint = currentMessage.SystemHint ??= new QQSystemHintMessage();
            var participants = new List<(string Uid, string Uin, string Nickname)>();
            var textParts = new List<string>();
            var displayParts = new List<string>();
            string? actionImageUrl = null;

            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;

                var type = GetJsonString(item, "type");
                if (string.Equals(type, "qq", StringComparison.OrdinalIgnoreCase))
                {
                    var nickname = NormalizeSystemHintText(GetJsonString(item, "nm"));
                    var uid = FirstNonEmpty(
                        GetJsonString(item, "uid"),
                        GetJsonString(item, "jp"),
                        GetJsonString(item, "uin"));
                    var uin = GetJsonString(item, "uin")?.Trim() ?? string.Empty;

                    participants.Add((NormalizeSystemHintText(uid), uin, nickname));
                    if (!string.IsNullOrWhiteSpace(nickname))
                    {
                        displayParts.Add(nickname);
                    }

                    continue;
                }

                if (!string.Equals(type, "img", StringComparison.OrdinalIgnoreCase))
                {
                    var text = NormalizeSystemHintText(GetJsonString(item, "txt"));
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        textParts.Add(text);
                        displayParts.Add(text);
                    }

                    continue;
                }

                actionImageUrl ??= GetJsonString(item, "src")?.Trim();
            }

            for (var i = 0; i < participants.Count; i++)
            {
                var participant = participants[i];
                AddOrUpdateSystemHintParticipant(
                    hint,
                    new QQSystemHintParticipant(participant.Uid, participant.Nickname));
                SetSystemHintPropertyIfMissing(hint, $"uin_str{i + 1}", participant.Uin);
            }

            SetSystemHintPropertyIfMissing(hint, "action_img_url", actionImageUrl);
            if (displayParts.Count > 0)
            {
                SetSystemHintPropertyIfMissing(hint, "display_text", NormalizeSystemHintText(string.Concat(displayParts)));
            }

            if (textParts.Count == 0)
                return;

            SetSystemHintPropertyIfMissing(hint, "action_str", textParts[0]);
            if (participants.Count <= 1)
            {
                SetSystemHintPropertyIfMissing(hint, "single_actor", "1");
            }
            else if (textParts.Count > 1)
            {
                SetSystemHintPropertyIfMissing(hint, "suffix_str", string.Concat(textParts.Skip(1)).Trim());
            }
        }
        catch
        {
            // Some system hints use the same field for opaque text; keep the raw JSON string only.
        }
    }

    private static void AddOrUpdateSystemHintParticipant(
        QQSystemHintMessage hint,
        QQSystemHintParticipant participant)
    {
        var normalizedParticipant = new QQSystemHintParticipant(
            NormalizeSystemHintText(participant.Uid),
            NormalizeSystemHintText(participant.Nickname));
        if (string.IsNullOrWhiteSpace(normalizedParticipant.Uid) &&
            string.IsNullOrWhiteSpace(normalizedParticipant.Nickname))
        {
            return;
        }

        for (var i = 0; i < hint.Participants.Count; i++)
        {
            var existing = hint.Participants[i];
            var normalizedExisting = new QQSystemHintParticipant(
                NormalizeSystemHintText(existing.Uid),
                NormalizeSystemHintText(existing.Nickname));
            var sameUid = !string.IsNullOrWhiteSpace(normalizedParticipant.Uid) &&
                          string.Equals(normalizedExisting.Uid, normalizedParticipant.Uid, StringComparison.Ordinal);
            var sameName = string.IsNullOrWhiteSpace(normalizedExisting.Uid) &&
                           string.IsNullOrWhiteSpace(normalizedParticipant.Uid) &&
                           !string.IsNullOrWhiteSpace(normalizedParticipant.Nickname) &&
                           string.Equals(normalizedExisting.Nickname, normalizedParticipant.Nickname, StringComparison.Ordinal);
            if (!sameUid && !sameName)
                continue;

            if (!string.Equals(existing.Uid, normalizedExisting.Uid, StringComparison.Ordinal) ||
                !string.Equals(existing.Nickname, normalizedExisting.Nickname, StringComparison.Ordinal) ||
                (string.IsNullOrWhiteSpace(normalizedExisting.Nickname) &&
                 !string.IsNullOrWhiteSpace(normalizedParticipant.Nickname)))
            {
                hint.Participants[i] = new QQSystemHintParticipant(
                    string.IsNullOrWhiteSpace(normalizedExisting.Uid) ? normalizedParticipant.Uid : normalizedExisting.Uid,
                    string.IsNullOrWhiteSpace(normalizedParticipant.Nickname) ? normalizedExisting.Nickname : normalizedParticipant.Nickname);
            }

            return;
        }

        hint.Participants.Add(normalizedParticipant);
    }

    private static void SetSystemHintPropertyIfMissing(
        QQSystemHintMessage hint,
        string name,
        string? value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !string.IsNullOrWhiteSpace(hint.GetProperty(name)))
        {
            return;
        }

        hint.SetProperty(name, value);
    }

    private static string? GetJsonString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property)
            ? GetJsonString(property)
            : null;
    }

    private static string? GetJsonString(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    private static bool TrySkipLastField(CodedInputStream input)
    {
        try
        {
            input.SkipLastField();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadTruncatedLengthDelimitedPayload(
        byte[] message,
        long lengthPosition,
        out byte[] payload)
    {
        payload = [];
        if (lengthPosition < 0 || lengthPosition > message.Length)
            return false;

        var position = (int)lengthPosition;
        if (!TryReadVarint32(message, ref position, out var length))
            return false;

        var remaining = message.Length - position;
        if (remaining <= 0)
            return false;

        var safeLength = length <= remaining ? (int)length : remaining;
        payload = message.AsSpan(position, safeLength).ToArray();
        return payload.Length > 0;
    }

    private static void ReadReplyField(
        QQMessageSegment currentMessage,
        int key,
        uint tag,
        CodedInputStream input)
    {
        var reply = currentMessage.Reply ??= new QQReplyMessage();

        switch (key)
        {
            case 47401:
                reply.ReplySegmentId = input.ReadInt64();
                break;
            case 47402:
                reply.MessageSeq = input.ReadInt64();
                break;
            case 47403:
                reply.SenderId = input.ReadUInt32();
                break;
            case 47404:
                reply.MessageTime = input.ReadInt32();
                break;
            case 47410 when WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited:
                ParseReplySourceMetadata(input.ReadBytes().ToByteArray(), reply);
                UpdateReplySourceGroupId(reply);
                break;
            case 47411:
                reply.PeerId = input.ReadUInt32();
                UpdateReplySourceGroupId(reply);
                break;
            case 47412 when WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited:
                reply.SourceGroupName = input.ReadBytes().ToStringUtf8();
                UpdateReplySourceGroupId(reply);
                break;
            case 47413:
                reply.PreviewText = input.ReadBytes().ToStringUtf8();
                break;
            case 47415:
                reply.Flag = input.ReadInt32();
                break;
            case 47416:
                reply.InternalMessageId = input.ReadInt64();
                break;
            case 47419:
                reply.MessageSeq2 = input.ReadInt64();
                break;
            case 47422:
                reply.MessageId = input.ReadInt64();
                break;
            case 47423 when WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited:
                AppendReplyPreviewSegments(reply, input.ReadBytes().ToByteArray());
                break;
            default:
                input.SkipLastField();
                break;
        }
    }

    private static void ParseReplySourceMetadata(byte[] data, QQReplyMessage reply)
    {
        var input = new CodedInputStream(data);
        while (!input.IsAtEnd)
        {
            var tag = input.ReadTag();
            if (tag == 0)
                break;

            var key = WireFormat.GetTagFieldNumber(tag);
            if (key == 1 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
            {
                ParseReplySourceIdentity(input.ReadBytes().ToByteArray(), reply);
                continue;
            }

            if (key == 2 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
            {
                ParseReplyTargetMetadata(input.ReadBytes().ToByteArray(), reply);
                continue;
            }

            input.SkipLastField();
        }
    }

    private static void ParseReplySourceIdentity(byte[] data, QQReplyMessage reply)
    {
        var input = new CodedInputStream(data);
        while (!input.IsAtEnd)
        {
            var tag = input.ReadTag();
            if (tag == 0)
                break;

            var key = WireFormat.GetTagFieldNumber(tag);
            if (key is 7 or 8 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
            {
                ParseReplySourceSender(input.ReadBytes().ToByteArray(), reply);
                continue;
            }

            input.SkipLastField();
        }
    }

    private static void ParseReplySourceSender(byte[] data, QQReplyMessage reply)
    {
        var input = new CodedInputStream(data);
        while (!input.IsAtEnd)
        {
            var tag = input.ReadTag();
            if (tag == 0)
                break;

            var key = WireFormat.GetTagFieldNumber(tag);
            if (key is 4 or 6 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
            {
                reply.SourceSenderName = input.ReadBytes().ToStringUtf8();
                continue;
            }

            input.SkipLastField();
        }
    }

    private static void ParseReplyTargetMetadata(byte[] data, QQReplyMessage reply)
    {
        var input = new CodedInputStream(data);
        while (!input.IsAtEnd)
        {
            var tag = input.ReadTag();
            if (tag == 0)
                break;

            var key = WireFormat.GetTagFieldNumber(tag);
            var wireType = WireFormat.GetTagWireType(tag);
            switch (key)
            {
                case 1 when wireType == WireFormat.WireType.Varint:
                    reply.TargetConversationType = input.ReadInt32();
                    UpdateReplySourceGroupId(reply);
                    break;
                case 2 when wireType == WireFormat.WireType.Varint:
                    reply.TargetConversationSubType1 = input.ReadInt32();
                    break;
                case 3 when wireType == WireFormat.WireType.Varint:
                    reply.TargetConversationSubType2 = input.ReadInt32();
                    break;
                case 5:
                    if (reply.MessageSeq == 0)
                        reply.MessageSeq = input.ReadInt64();
                    else
                        input.SkipLastField();
                    break;
                case 6:
                    if (reply.MessageTime == 0)
                        reply.MessageTime = input.ReadInt32();
                    else
                        input.SkipLastField();
                    break;
                case 12:
                    reply.MessageRandom = input.ReadInt64();
                    break;
                default:
                    input.SkipLastField();
                    break;
            }
        }
    }

    private static void UpdateReplySourceGroupId(QQReplyMessage reply)
    {
        reply.SourceGroupId = reply.PeerId != 0 && IsReplySourceGroup(reply)
            ? reply.PeerId
            : 0;
    }

    private static bool IsReplySourceGroup(QQReplyMessage reply)
    {
        return !string.IsNullOrWhiteSpace(reply.SourceGroupName) ||
               reply.TargetConversationType == QQReplyMessage.GroupTargetConversationType;
    }

    private static void AppendReplyPreviewSegments(QQReplyMessage reply, byte[] data)
    {
        var segments = ParseReplyPreviewSegments(data);
        if (segments.Count == 0)
            return;

        reply.Segments = reply.Segments.Count == 0
            ? segments
            : reply.Segments.Concat(segments).ToArray();
    }

    private static IReadOnlyList<QQMessageSegment> ParseReplyPreviewSegments(byte[] data)
    {
        if (data.Length == 0)
            return [];

        try
        {
            return ParseMessage(data).Segments;
        }
        catch
        {
            try
            {
                return [ParseMessageSegment(data)];
            }
            catch
            {
                return [];
            }
        }
    }

    public static IReadOnlyList<QQForwardedMessage> ParseForwardedMessages(byte[] subContent)
    {
        return ParseForwardedMessages(subContent, 0);
    }

    public static QQForwardedMessage ParseEmbeddedMessageRecord(byte[] data)
    {
        QQForwardedMessage? message = null;
        try
        {
            message = ParseForwardedMessage(data, 0);
            if (message.Segments.Count > 0 || message.NestedForwardedMessages.Count > 0)
                return message;
        }
        catch
        {
        }

        try
        {
            var segment = ParseMessageSegment(data);
            if (HasMessageSegmentOwnContent(segment))
            {
                message ??= new QQForwardedMessage();
                message.Segments = [segment];
                return message;
            }
        }
        catch
        {
        }

        try
        {
            var content = ParseMessage(data);
            message ??= new QQForwardedMessage();
            message.Segments = content.Segments;
            return message;
        }
        catch
        {
        }

        if (message is not null)
            return message;

        throw new InvalidOperationException("Embedded message record parsing failed.");
    }

    private static bool HasMessageSegmentOwnContent(QQMessageSegment segment)
    {
        return segment.Type != default ||
               !string.IsNullOrWhiteSpace(segment.Text) ||
               !string.IsNullOrWhiteSpace(segment.AltText) ||
               segment.FaceId is not null ||
               segment.SystemHint is not null ||
               segment.MediaFileSize is > 0 ||
               !string.IsNullOrWhiteSpace(segment.ImageFileName) ||
               segment.ImageMd5 is { Length: > 0 } ||
               !string.IsNullOrWhiteSpace(segment.ImageLocalPath) ||
               !string.IsNullOrWhiteSpace(segment.ImageThumbnailPath) ||
               !string.IsNullOrWhiteSpace(segment.ImageLargePath) ||
               !string.IsNullOrWhiteSpace(segment.ImageOriginalPath) ||
               !string.IsNullOrWhiteSpace(segment.MarketFaceName) ||
               segment.MarketFaceImageIdBytes is { Length: > 0 } ||
               !string.IsNullOrWhiteSpace(segment.AppJson) ||
               !string.IsNullOrWhiteSpace(segment.Xml);
    }

    private static IReadOnlyList<QQForwardedMessage> ParseForwardedMessages(byte[] subContent, int depth)
    {
        var root = new CodedInputStream(subContent);
        var messages = new List<QQForwardedMessage>();

        if (depth > MaxForwardedMessageDepth)
            return messages;

        while (!root.IsAtEnd)
        {
            var tag = root.ReadTag();
            if (tag == 0)
                break;

            var fieldNumber = WireFormat.GetTagFieldNumber(tag);
            if (fieldNumber != 40900 || WireFormat.GetTagWireType(tag) != WireFormat.WireType.LengthDelimited)
            {
                root.SkipLastField();
                continue;
            }

            messages.Add(ParseForwardedMessage(root.ReadBytes().ToByteArray(), depth));
        }

        return messages;
    }

    private static QQForwardedMessage ParseForwardedMessage(byte[] data, int depth)
    {
        var input = new CodedInputStream(data);
        var message = new QQForwardedMessage();
        var segments = new List<QQMessageSegment>();
        var nestedMessages = new List<QQForwardedMessage>();

        while (!input.IsAtEnd)
        {
            var tag = input.ReadTag();
            if (tag == 0)
                break;

            var key = WireFormat.GetTagFieldNumber(tag);
            try
            {
                switch (key)
                {
                    case 40001:
                        message.MessageId = input.ReadInt64();
                        break;
                    case 40003:
                        message.MessageSeq = input.ReadInt64();
                        break;
                    case 40010:
                        message.ChatType = (ChatType)input.ReadInt32();
                        break;
                    case 40011:
                        message.MessageType = (MessageType)input.ReadInt32();
                        break;
                    case 40012:
                        message.SubMessageType = (SubMessageType)input.ReadInt32();
                        break;
                    case 40020:
                        message.SenderUid = input.ReadBytes().ToStringUtf8();
                        break;
                    case 40021:
                        message.PeerUid = input.ReadBytes().ToStringUtf8();
                        break;
                    case 40030:
                        message.SavedGroupId = input.ReadUInt32();
                        break;
                    case 40033:
                        message.SenderId = input.ReadUInt32();
                        break;
                    case 40050:
                        message.MessageTime = input.ReadInt32();
                        break;
                    case 40090:
                        message.SendMemberName = input.ReadBytes().ToStringUtf8();
                        break;
                    case 40093:
                        message.SendNickName = input.ReadBytes().ToStringUtf8();
                        break;
                    case 40600:
                        message.AvatarUrl = ParseForwardedMessageAvatarUrl(input.ReadBytes().ToByteArray());
                        break;
                    case 40800:
                        segments.Add(ParseForwardedMessageSegment(input.ReadBytes().ToByteArray()));
                        break;
                    case 40900 when WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited:
                        nestedMessages.AddRange(ParseNestedForwardedMessages(input.ReadBytes().ToByteArray(), depth + 1));
                        break;
                    default:
                        input.SkipLastField();
                        break;
                }
            }
            catch
            {
                try
                {
                    input.SkipLastField();
                }
                catch
                {
                    break;
                }
            }
        }

        message.Segments = segments;
        message.NestedForwardedMessages = nestedMessages;
        return message;
    }

    private static IReadOnlyList<QQForwardedMessage> ParseNestedForwardedMessages(byte[] data, int depth)
    {
        if (data.Length == 0 || depth > MaxForwardedMessageDepth)
            return [];

        try
        {
            var message = ParseForwardedMessage(data, depth);
            if (HasForwardedMessageOwnContent(message))
                return [message];

            if (message.NestedForwardedMessages.Count > 0)
                return message.NestedForwardedMessages;
        }
        catch
        {
        }

        try
        {
            return ParseForwardedMessages(data, depth);
        }
        catch
        {
            return [];
        }
    }

    private static bool HasForwardedMessageOwnContent(QQForwardedMessage message)
    {
        return message.MessageId != 0 ||
               message.MessageSeq != 0 ||
               message.SenderId != 0 ||
               message.Segments.Count > 0;
    }

    private static string? ParseForwardedMessageAvatarUrl(byte[] data)
    {
        var input = new CodedInputStream(data);
        while (!input.IsAtEnd)
        {
            var tag = input.ReadTag();
            if (tag == 0)
                break;

            var key = WireFormat.GetTagFieldNumber(tag);
            if (key == 42341 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
            {
                var url = ParseForwardedMessageAvatarInfo(input.ReadBytes().ToByteArray());
                if (!string.IsNullOrWhiteSpace(url))
                    return url;

                continue;
            }

            input.SkipLastField();
        }

        return null;
    }

    private static string? ParseForwardedMessageAvatarInfo(byte[] data)
    {
        var input = new CodedInputStream(data);
        while (!input.IsAtEnd)
        {
            var tag = input.ReadTag();
            if (tag == 0)
                break;

            var key = WireFormat.GetTagFieldNumber(tag);
            if (key == 42346 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
            {
                return input.ReadBytes().ToStringUtf8();
            }

            input.SkipLastField();
        }

        return null;
    }

    private static QQMessageSegment ParseForwardedMessageSegment(byte[] data)
    {
        try
        {
            return ParseMessageSegment(data);
        }
        catch
        {
            return ParseMessage(data).FirstSegment;
        }
    }
}

public class QQProfileInfoReader : IQQDatabase
{
    private readonly ConcurrentDictionary<string, long> _uinByUid = new(StringComparer.Ordinal);
    private readonly Lock _uinLookupLock = new();

    public QQProfileInfoDbContext DbContext { get; private set; } = null!;

    public DatabaseSchema Schema { get; private set; } = null!;

    /// <summary>资料表的实际表名: profile_info_v6, 旧版 QQNT 是 profile_info_v2; 都没有时为 null</summary>
    public string? ProfileInfoTableName => Schema?.ResolveTable<QQProfileInfoEntry>();

    public RawDatabase RawDatabase { get; }
    public QQDatabaseType DatabaseType => QQDatabaseType.ProfileInfo;
    public string DatabaseFilePath => RawDatabase.DatabaseFilePath;

    public QQProfileInfoReader(string databaseFilePath, bool useVFS = false)
    {
        RawDatabase = new(databaseFilePath, useVFS);
    }

    public QQProfileInfoReader(
        string databaseFilePath,
        string cipherPassword,
        HashAlgorithmName? cipherKdfAlgorithm = null,
        HashAlgorithmName? cipherHmacAlgorithm = null,
        int cipherPageSize = 4096,
        int cipherKdfIter = 4000,
        bool useVFS = true)
    {
        RawDatabase = new(
            databaseFilePath,
            cipherPassword,
            cipherKdfAlgorithm,
            cipherHmacAlgorithm,
            cipherPageSize,
            cipherKdfIter,
            useVFS);
    }

    public void Initialize()
    {
        try
        {
            RawDatabase.Initialize();
            Schema = DatabaseSchema.Read(RawDatabase.Database);
            var connection = new QQNTDbConnection(RawDatabase.Database, RawDatabase.DatabaseFilePath);
            var optionsBuilder = new DbContextOptionsBuilder<QQProfileInfoDbContext>();
            optionsBuilder.UseSqlite(connection).UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking).UseSchemaMappedModel();
            DbContext = new QQProfileInfoDbContext(optionsBuilder.Options, Schema);
        }
        catch
        {
            DbContext?.Dispose();
            RawDatabase.Dispose();
            throw;
        }
    }

    /// <summary>
    /// nt_uid 换 QQ 号: 先查资料表, 再查好友表, 都按 1000 (nt_uid) 列的主键索引; 查不到返回 0. 结果按 uid 缓存
    /// </summary>
    public long FindUinByUid(string uid)
    {
        if (_uinByUid.TryGetValue(uid, out var uin))
            return uin;

        lock (_uinLookupLock)
        {
            if (_uinByUid.TryGetValue(uid, out uin))
                return uin;

            try
            {
                uin = ProfileInfoTableName is { } profileTable ? LookupUin(profileTable, uid) : 0;
                if (uin == 0 && Schema.HasTable("buddy_list"))
                    uin = LookupUin("buddy_list", uid);
            }
            catch
            {
                // Closed or unreadable database: report unknown without caching it
                return 0;
            }

            _uinByUid[uid] = uin;
            return uin;
        }
    }

    /// <summary>
    /// QQ 号换 nt_uid: 按资料表 1002 (QQ 号) 列的索引查, 只对应一个 uid 时返回, 查不到或不唯一返回 null.
    /// 安卓 QQNT 的资料表里同一个 QQ 号可能有多个 uid
    /// </summary>
    public string? FindUidByUin(long uin)
    {
        if (uin <= 0 || ProfileInfoTableName is not { } table)
            return null;

        lock (_uinLookupLock)
        {
            var database = RawDatabase.Database;
            var sql = $"SELECT DISTINCT [1000] FROM \"{table}\" WHERE [1002] = ?1 AND [1000] <> '' LIMIT 2";
            if (SQLitePCL.raw.sqlite3_prepare_v2(database, sql, out var statement) != SQLitePCL.raw.SQLITE_OK)
                throw new InvalidOperationException(SQLitePCL.raw.sqlite3_errmsg(database).utf8_to_string());

            try
            {
                SQLitePCL.raw.sqlite3_bind_int64(statement, 1, uin);
                var uids = new List<string>(2);
                while (SQLitePCL.raw.sqlite3_step(statement) == SQLitePCL.raw.SQLITE_ROW)
                    uids.Add(SQLitePCL.raw.sqlite3_column_text(statement, 0).utf8_to_string());
                return uids.Count == 1 ? uids[0] : null;
            }
            finally
            {
                SQLitePCL.raw.sqlite3_finalize(statement);
            }
        }
    }

    private long LookupUin(string table, string uid)
    {
        var database = RawDatabase.Database;
        var sql = $"SELECT [1002] FROM \"{table}\" WHERE [1000] = ?1 AND [1002] > 0 LIMIT 1";
        if (SQLitePCL.raw.sqlite3_prepare_v2(database, sql, out var statement) != SQLitePCL.raw.SQLITE_OK)
            throw new InvalidOperationException(SQLitePCL.raw.sqlite3_errmsg(database).utf8_to_string());

        try
        {
            SQLitePCL.raw.sqlite3_bind_text(statement, 1, uid);
            return SQLitePCL.raw.sqlite3_step(statement) == SQLitePCL.raw.SQLITE_ROW
                ? SQLitePCL.raw.sqlite3_column_int64(statement, 0)
                : 0;
        }
        finally
        {
            SQLitePCL.raw.sqlite3_finalize(statement);
        }
    }

    public void Dispose()
    {
        DbContext?.Dispose();
        RawDatabase.Dispose();
    }
}
