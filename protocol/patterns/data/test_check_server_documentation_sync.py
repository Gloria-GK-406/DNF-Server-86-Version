import contextlib
import importlib.util
import io
import pathlib
import sys
import tempfile
import textwrap
import unittest

HERE = pathlib.Path(__file__).parent
sys.path.insert(0, str(HERE))
SPEC = importlib.util.spec_from_file_location(
    "check_server_documentation_sync", HERE / "check-server-documentation-sync.py"
)
check = importlib.util.module_from_spec(SPEC)
sys.modules[SPEC.name] = check
SPEC.loader.exec_module(check)

CATALOG = """
namespace Dfo.Server.Data.Networking;
public enum ClientMessageType
{
    ChannelSample = 0x06,
    GameOne = 0x0001_0101,
    GameTwo = 0x0001_0102,
    GameThree = 0x0001_0103,
    GameShared = 0x0001_02E6, // same number as the push below { }
}
public enum ServerMessageType
{
    GameOneReply = 0x0001_0101,
    GameTwoReply = 0x0001_0102,
    GameAliased = (int)ClientMessageType.GameThree,
    GameSharedNotice = 0x0000_02E6,
    GameSyntheticNotice = 0x0007_0009,
}
"""

SHARED = """
public static class GameProtocol
{
    public const ushort SampleType = 0x0084;
    public const ushort FamilyType = 0x0205;
}
public static IServiceCollection AddGameCmdMessageDecoder<TDecoder>(this IServiceCollection services) {}
"""

# The scan guard needs one registration of each family; every fixture starts from these.
BASELINE = """
services.AddGameCmdMessageDecoder<SampleDecoder>(GameProtocol.SampleType);
services.AddGameCmdMessageEncoder<SampleReply, SampleReplyEncoder>();
services.AddGameNotiMessageEncoder<SampleNotice, SampleNoticeEncoder>();
class SampleReply : IGameCmdMessage { }
class SampleNotice : IGameNotiMessage { }
"""


def encoder(name, message, result, base="GameCmdMessageEncoder"):
    return (
        f"internal sealed class {name} : {base}<{message}> {{\n"
        f"    protected override IReadOnlyList<GameMessagePayload> EncodePayloads({message} message) =>\n"
        f"        {result};\n}}\n"
    )


BASELINE += encoder("SampleReplyEncoder", "SampleReply", "OnePayload(GameProtocol.SampleType, null)")
BASELINE += encoder("SampleNoticeEncoder", "SampleNotice", "OnePayload(0x0013, null)")


class DocumentationSyncTests(unittest.TestCase):
    def setUp(self):
        temporary_directory = tempfile.TemporaryDirectory()
        self.addCleanup(temporary_directory.cleanup)
        self.root = pathlib.Path(temporary_directory.name)
        self.protocol = self.root / "protocol"
        self.write("Server/src/Dfo.Server.Data/Networking/NetworkMessages.cs", CATALOG)
        self.write("Server/src/Dfo.Server.Protocol/Game/Shared.cs", SHARED)
        self.source("Baseline.cs", BASELINE)
        self.write("protocol/catalog.md", "")
        self.overrides()

    def write(self, name, text):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")

    def source(self, name, text):
        self.write(f"Server/src/Dfo.Server.Protocol/Game/{name}", textwrap.dedent(text))

    def register(self, body):
        self.source("Slice.cs", "internal static class SliceRegistration {\n"
                    "    internal static void AddSlice(this IServiceCollection services) {\n"
                    f"{textwrap.dedent(body)}\n    }}\n}}\n")

    def overrides(self, *rows):
        lines = ["family\tsymbol\ttype\tsource\treason", *("\t".join(row) for row in rows)]
        self.write("protocol/patterns/data/server-wire-overrides.tsv", "\n".join(lines) + "\n")

    def run_check(self):
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            exit_code = check.main(["--repo-root", str(self.root)])
        return exit_code, output.getvalue()

    def identities(self):
        """Every recognised identity surfaces as a gap while the fixture catalog is empty."""
        _, output = self.run_check()
        found = set()
        for line in output.splitlines():
            words = line.split()
            if words[:2] == ["catalog", "missing"]:
                found.add((("C2S" if words[3] == "inbound" else "S2C"), words[4], int(words[5], 16)))
        return found - {("C2S", "CMD", 0x0084), ("S2C", "CMD", 0x0084), ("S2C", "NOTI", 0x0013)}

    def unresolved(self):
        _, output = self.run_check()
        section = output.split("recognition failures:", 1)[1].split("documentation gaps:", 1)[0]
        return [line.strip() for line in section.splitlines() if line.startswith("    ")]

    def assert_only_unresolved(self, *fragments):
        self.assertEqual(set(), self.identities())
        lines = self.unresolved()
        self.assertEqual(len(fragments), len(lines), lines)
        for fragment, line in zip(fragments, lines):
            self.assertIn(fragment, line)


class InboundTests(DocumentationSyncTests):
    def assert_inbound(self, *values):
        self.assertEqual([], self.unresolved())
        self.assertEqual({("C2S", "CMD", value) for value in values}, self.identities())

    def test_loop_over_local_array_registers_every_element(self):
        self.register("""
            ClientMessageType[] types =
            [
                ClientMessageType.GameOne, // first
                ClientMessageType.GameTwo,
            ];
            services.Bind([.. types.Select(type => new Binding(type, typeof(Request)))]);
            foreach (var type in types)
            {
                services.AddGameCmdMessageDecoder<LoopDecoder>(type);
                services.RegisterProtocolMessageHandler<Handler, Request, Command>(type);
            }
        """)
        self.assert_inbound(0x0101, 0x0102)

    def test_loop_without_braces_over_inline_and_spread_lists(self):
        self.register("""
            var first = new[] { ClientMessageType.GameOne };
            foreach (ClientMessageType type in [.. first, ClientMessageType.GameThree])
                services.AddGameCmdMessageDecoder<LoopDecoder>(type);
        """)
        self.assert_inbound(0x0101, 0x0103)

    def test_same_variable_name_is_resolved_in_its_own_scope(self):
        self.register("""
            ClientMessageType[] first = [ClientMessageType.GameOne];
            ClientMessageType[] second = [ClientMessageType.GameTwo];
            foreach (var type in first) { services.AddGameCmdMessageDecoder<FirstDecoder>(type); }
            foreach (var type in second) { services.AddGameCmdMessageDecoder<SecondDecoder>(type); }
        """)
        self.source("Other.cs", """
            static class Other { static void Add(IServiceCollection services) {
                const ClientMessageType type = ClientMessageType.GameThree;
                services.AddGameCmdMessageDecoder<OtherDecoder>(type);
            } }
        """)
        self.assert_inbound(0x0101, 0x0102, 0x0103)

    def test_family_decoder_reads_the_wire_type_not_the_produced_member(self):
        self.register("""
            services.AddGameCmdFamilyDecoder<LiteralDecoder>(0x0204, ClientMessageType.GameOne);
            services.AddGameCmdFamilyDecoder<ConstantDecoder>(GameProtocol.FamilyType, ClientMessageType.GameOne);
        """)
        self.assert_inbound(0x0204, 0x0205)

    def test_commented_out_registration_is_not_counted(self):
        self.register("""
            // services.AddGameCmdMessageDecoder<OldDecoder>(ClientMessageType.GameOne);
            /* services.AddGameCmdMessageDecoder<OldDecoder>(ClientMessageType.GameTwo); */
            Log("services.AddGameCmdMessageDecoder<OldDecoder>(ClientMessageType.GameThree); {");
        """)
        self.assert_inbound()

    def test_unknown_element_reports_the_whole_loop(self):
        self.register("""
            ClientMessageType[] types = [ClientMessageType.GameOne, ClientMessageType.GameRemoved];
            foreach (var type in types) services.AddGameCmdMessageDecoder<LoopDecoder>(type);
        """)
        self.assert_only_unresolved("ClientMessageType.GameRemoved is not a known CMD catalog member")

    def test_channel_member_is_not_a_game_cmd(self):
        self.register("services.AddGameCmdMessageDecoder<ChannelDecoder>(ClientMessageType.ChannelSample);")
        self.assert_only_unresolved("ClientMessageType.ChannelSample is not a known CMD catalog member")

    def test_values_that_are_not_closed_in_source_are_reported(self):
        cases = {
            "filtered loop": ("""
                ClientMessageType[] types = [ClientMessageType.GameOne, ClientMessageType.GameTwo];
                foreach (var type in types)
                {
                    if (type == ClientMessageType.GameOne) continue;
                    services.AddGameCmdMessageDecoder<D>(type);
                }""", "filters what it registers"),
            "computed collection": ("""
                foreach (var type in Enum.GetValues<ClientMessageType>())
                    services.AddGameCmdMessageDecoder<D>(type);""", "is not a literal list"),
            "rewritten array": ("""
                ClientMessageType[] types = [ClientMessageType.GameOne];
                types[0] = Choose();
                foreach (var type in types) services.AddGameCmdMessageDecoder<D>(type);""",
                "written again"),
            "lambda parameter": ("""
                Each(type => services.AddGameCmdMessageDecoder<D>(type));""",
                "neither a method local nor a foreach variable"),
            "shadowing parameter": ("""
                const ClientMessageType type = ClientMessageType.GameOne;
                static void Add(IServiceCollection services, ClientMessageType type) =>
                    services.AddGameCmdMessageDecoder<D>(type);""", "redeclared as a parameter"),
            "call": ("services.AddGameCmdMessageDecoder<D>(ResolveType());", "ResolveType()"),
            "missing argument": ("services.AddGameCmdMessageDecoder<D>();", "unparsed C2S decoder"),
            "unknown constant": (
                "services.AddGameCmdMessageDecoder<D>(OtherCodec.SampleType);", "OtherCodec.SampleType"),
            "bare constant of another type": (
                "services.AddGameCmdMessageDecoder<D>(SampleType);", "neither a method local"),
        }
        for name, (body, reason) in cases.items():
            with self.subTest(name):
                self.register(body)
                self.assert_only_unresolved(reason)

    def test_type_level_array_is_reported_because_it_can_change_elsewhere(self):
        self.source("Slice.cs", """
            namespace Sample {
            static class Slice {
                static ClientMessageType[] types = [ClientMessageType.GameOne];
                static void Add(IServiceCollection services) {
                    foreach (var type in types) services.AddGameCmdMessageDecoder<D>(type);
                }
            } }
        """)
        self.assert_only_unresolved("types is neither a method local")


class OutboundTests(DocumentationSyncTests):
    def reply(self, declaration, result="OnePayload(message, null)", family="Cmd"):
        self.source("Slice.cs",
                    f"services.AddGame{family}MessageEncoder<Reply, ReplyEncoder>();\n"
                    f"{textwrap.dedent(declaration)}\n"
                    + encoder("ReplyEncoder", "Reply", result, f"Game{family}MessageEncoder"))

    def assert_outbound(self, family, *values):
        self.assertEqual([], self.unresolved())
        self.assertEqual({("S2C", family, value) for value in values}, self.identities())

    def test_message_identity_comes_from_its_catalog_member(self):
        self.reply("record Reply(byte Code) : IGameCmdMessage "
                   "{ public ServerMessageType MessageType => ServerMessageType.GameOneReply; }")
        self.assert_outbound("CMD", 0x0101)

    def test_aliased_and_cast_members(self):
        for expression in ("ServerMessageType.GameAliased", "(ServerMessageType)ClientMessageType.GameThree"):
            with self.subTest(expression):
                self.reply(f"record Reply : IGameCmdMessage {{ public ServerMessageType MessageType => {expression}; }}")
                self.assert_outbound("CMD", 0x0103)

    def test_synthetic_catalog_bits_do_not_reach_the_wire(self):
        self.reply("record Reply : IGameNotiMessage "
                   "{ public ServerMessageType MessageType => ServerMessageType.GameSyntheticNotice; }", family="Noti")
        self.assert_outbound("NOTI", 0x0009)

    def test_every_branch_of_a_conditional_or_switch_identity_counts(self):
        cases = (
            "First ? ServerMessageType.GameOneReply : ServerMessageType.GameTwoReply",
            "Kind switch { Kind.A => ServerMessageType.GameOneReply, Kind.B when First => ServerMessageType.GameTwoReply,"
            " _ => throw new InvalidDataException() }",
        )
        for expression in cases:
            with self.subTest(expression):
                self.reply(f"record Reply(bool First, Kind Kind) : IGameCmdMessage "
                           f"{{ public ServerMessageType MessageType => {expression}; }}")
                self.assert_outbound("CMD", 0x0101, 0x0102)

    def test_encoder_with_block_body_and_throwing_branch(self):
        self.source("Slice.cs", """
            services.AddGameCmdMessageEncoder<Reply, ReplyEncoder>();
            record Reply : IGameCmdMessage { public ServerMessageType MessageType => ServerMessageType.GameOneReply; }
            class ReplyEncoder : GameCmdMessageEncoder<Reply> {
                protected override IReadOnlyList<GameMessagePayload> EncodePayloads(Reply message) {
                    if (message.Text?.Length is null) return OnePayload(0x0301, new byte[] { 0, 1 });
                    return message.Ready ? OnePayload(message, null) : throw new InvalidOperationException();
                }
            }
        """)
        self.assert_outbound("CMD", 0x0101, 0x0301)

    def test_inherited_identity_uses_the_derived_type(self):
        self.source("Slice.cs", """
            services.AddGameNotiMessageEncoder<Game.Events.State, SharedEncoder<Game.Events.State>>();
            abstract record StateBase { public ServerMessageType MessageType => (ServerMessageType)Type; internal abstract ushort Type { get; } }
            sealed record State(Snapshot Value) : StateBase, IGameNotiMessage { internal override ushort Type => 0x042D; }
        """ + encoder("SharedEncoder<TMessage>", "TMessage", "OnePayload(message, null)", "GameNotiMessageEncoder"))
        self.assert_outbound("NOTI", 0x042D)

    def test_private_generic_helper_expands_to_its_calls(self):
        self.source("Events/EventsRegistration.cs", """
            static class Events {
                static void Add(IServiceCollection services) { AddNoti<FirstState>(services); AddNoti<SecondState>(services); }
                private static void AddNoti<T>(IServiceCollection services) where T : StateBase =>
                    services.AddGameNotiMessageEncoder<T, StateEncoder<T>>();
            }
            record FirstState { internal ushort Type => 0x0301; }
            record SecondState { internal ushort Type => 0x0302; }
        """ + encoder("StateEncoder<TMessage>", "TMessage", "OnePayload(message.Type, null)"))
        self.assert_outbound("NOTI", 0x0301, 0x0302)

    def test_helper_that_other_files_can_call_is_reported(self):
        self.source("Slice.cs", """
            static class Events {
                internal static void AddNoti<T>(IServiceCollection services) =>
                    services.AddGameNotiMessageEncoder<T, StateEncoder<T>>();
            }
        """)
        self.assert_only_unresolved("callable from other files")

    def test_open_identities_are_reported_with_their_reason(self):
        fixed = "record Reply : IGameCmdMessage { public ServerMessageType MessageType => ServerMessageType.GameOneReply; }"
        cases = {
            "constructor argument": ("record Reply(ServerMessageType MessageType) : IGameCmdMessage;",
                                     "OnePayload(message, null)", "chosen by each constructor call"),
            "stored property": ("record Reply { public ServerMessageType MessageType { get; init; } }",
                                "OnePayload(message, null)", "stored or abstract"),
            "one unknown branch": (
                "record Reply(bool A) { public ServerMessageType MessageType => A ? ServerMessageType.GameOneReply : Other(); }",
                "OnePayload(message, null)", "Other()"),
            "arithmetic": ("record Reply(int Action) { public ushort Type => 0x0301; }",
                           "OnePayload(checked((ushort)(message.Type + message.Action)), null)", "message.Type + message.Action"),
            "one opaque result": (fixed, "message.Ready ? OnePayload(message, null) : Codec.Encode(message)",
                                  "without OnePayload"),
            "undeclared message": ("", "OnePayload(message, null)", "Reply has 0 declarations"),
            "ambiguous message": (fixed + fixed, "OnePayload(message, null)", "Reply has 2 declarations"),
        }
        for name, (declaration, result, reason) in cases.items():
            with self.subTest(name):
                self.reply(declaration, result)
                self.assert_only_unresolved(reason)

    def test_unparsed_registration_is_reported(self):
        self.source("Slice.cs", "services.AddGameNotiMessageEncoder<Reply, ReplyEncoder>(new object());")
        self.assert_only_unresolved("unparsed S2C NOTI encoder registration")

    def test_same_named_constants_stay_with_their_declaring_type(self):
        self.source("Slice.cs", """
            static class CreatureCodec { public const ushort SampleType = 0x0066; }
            services.AddGameNotiMessageEncoder<Creature, CreatureEncoder>();
            services.AddGameNotiMessageEncoder<Player, PlayerEncoder>();
        """ + encoder("CreatureEncoder", "Creature", "OnePayload(CreatureCodec.SampleType, null)")
            + encoder("PlayerEncoder", "Player", "OnePayload(GameProtocol.SampleType, null)"))
        self.assert_outbound("NOTI", 0x0066, 0x0084)

    def test_same_named_types_that_disagree_on_a_constant_have_no_value(self):
        for name, value in (("A.cs", "0x0301"), ("B.cs", "0x0302")):
            self.source(name, f"static class SharedCodec {{ public const ushort ReplyType = {value}; }}")
        self.reply("record Reply;", "OnePayload(SharedCodec.ReplyType, null)")
        self.assert_only_unresolved("SharedCodec.ReplyType is not a constant")

    def test_override_fills_an_open_identity_and_cannot_contradict_source(self):
        row = ("CMD", "Reply", "0x0101", "Game/Slice.cs", "reason")
        self.overrides(row)
        self.reply("record Reply(ServerMessageType MessageType) : IGameCmdMessage;")
        self.assert_outbound("CMD", 0x0101)

        self.reply("record Reply { public ServerMessageType MessageType => ServerMessageType.GameTwoReply; }")
        self.assertEqual({("S2C", "CMD", 0x0102)}, self.identities())
        self.assertIn("says 0x0101, source says 0x0102", self.unresolved()[0])

    def test_override_without_registration_is_reported(self):
        self.overrides(("NOTI", "Gone", "0x0101", "Game/Baseline.cs", "reason"))
        self.assert_only_unresolved("no matching registration")


class DirectionTests(DocumentationSyncTests):
    def setUp(self):
        super().setUp()
        self.source("Slice.cs", """
            services.AddGameCmdMessageDecoder<SharedDecoder>(ClientMessageType.GameShared);
            services.AddGameNotiMessageEncoder<SharedNotice, SharedNoticeEncoder>();
            record SharedNotice { public ServerMessageType MessageType => ServerMessageType.GameSharedNotice; }
        """ + encoder("SharedNoticeEncoder", "SharedNotice", "OnePayload(message, null)"))

    def test_one_number_is_two_identities(self):
        self.assertEqual({("C2S", "CMD", 0x02E6), ("S2C", "NOTI", 0x02E6)}, self.identities())

    def test_push_page_and_row_do_not_cover_the_request(self):
        self.write("protocol/game/server-to-client/NOTI-0x02E6.md", "")
        self.write("protocol/catalog.md", "| `0x00` NOTI | `0x02E6` | X |\n")
        _, output = self.run_check()

        self.assertIn("catalog missing registered inbound CMD 0x02E6", output)
        self.assertNotIn("outbound NOTI 0x02E6", output)
        self.assertIn("protocol page missing for C2S CMD 0x02E6: game/client-to-server/0x02E6.md", output)
        self.assertNotIn("NOTI-0x02E6.md", output)


class ReportTests(DocumentationSyncTests):
    def document_baseline(self):
        self.write("protocol/game/client-to-server/0x0084.md", "")
        self.write("protocol/game/server-to-client/NOTI-0x0013.md", "")
        self.write("protocol/catalog.md",
                   "| `0x01` | `0x0084` | X |\n| `0x01` CMD | `0x0084` | X |\n| `0x00` NOTI | `0x0013` | X |\n")

    def test_documented_fixture_passes(self):
        self.document_baseline()
        exit_code, output = self.run_check()
        self.assertEqual(0, exit_code, output)
        self.assertIn("recognition failures: 0\ndocumentation gaps: 0\nfailures: 0", output)

    def test_recognition_failure_alone_fails_and_is_not_a_documentation_gap(self):
        self.document_baseline()
        self.register("services.AddGameCmdMessageDecoder<D>(ResolveType());")
        exit_code, output = self.run_check()
        self.assertEqual(1, exit_code)
        self.assertIn("recognition failures: 1", output)
        self.assertIn("documentation gaps: 0\nfailures: 1", output)

    def test_broken_catalog_link_is_a_documentation_gap(self):
        self.document_baseline()
        self.write("protocol/catalog.md", (self.protocol / "catalog.md").read_text() + "[X](missing.md#part)\n")
        exit_code, output = self.run_check()
        self.assertEqual(1, exit_code)
        self.assertIn("documentation gaps: 1", output)
        self.assertIn("catalog link target does not exist: missing.md#part", output)

    def test_blind_scan_is_reported(self):
        self.source("Baseline.cs", "class Empty { }")
        self.assertEqual(3, sum("extracted from server source" in line for line in self.unresolved()))
        self.source("Baseline.cs", BASELINE + "class Broken {")
        self.assertTrue(any("unbalanced braces" in line for line in self.unresolved()))

    def test_missing_source_root_is_reported(self):
        self.assertEqual("scan", check.source_scan_failures(self.root / "missing", {}, [], [])[0].category)


if __name__ == "__main__":
    unittest.main()
