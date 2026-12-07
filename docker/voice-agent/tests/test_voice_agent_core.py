import unittest
from app.protocol import error_event, extract_tool_events, hello_ack, thinking_event, tts_sentence, tts_stop
from app.stream_chunker import SentenceChunker, clean_tts_text


class TestStreamChunker(unittest.TestCase):
    def test_clean_tts_text_strips_markdown(self) -> None:
        self.assertEqual(clean_tts_text("**Xin chào** `bạn`!"), "Xin chào bạn!")

    def test_sentence_chunker_streams_sentence_by_sentence(self) -> None:
        chunker = SentenceChunker()
        emitted: list[str] = []
        tokens = [
            "Tôi ",
            "tìm thấy ",
            "3 cuốn ",
            "sách về Python. ",
            "Bạn muốn ",
            "xem cuốn nào?",
        ]
        for token in tokens:
            emitted.extend(chunker.push(token))
        tail = chunker.flush()
        if tail:
            emitted.append(tail)

        self.assertEqual(
            emitted,
            [
                "Tôi tìm thấy 3 cuốn sách về Python.",
                "Bạn muốn xem cuốn nào?",
            ],
        )

    def test_sentence_chunker_does_not_split_decimal(self) -> None:
        chunker = SentenceChunker()
        emitted = chunker.push("Phiên bản Python 3.12 chạy rất nhanh. Hãy thử ngay")
        self.assertEqual(emitted, ["Phiên bản Python 3.12 chạy rất nhanh."])
        self.assertEqual(chunker.flush(), "Hãy thử ngay")


class TestProtocol(unittest.TestCase):
    def test_basic_builders(self) -> None:
        self.assertEqual(
            hello_ack("abc123"),
            {"type": "hello", "transport": "websocket", "session_id": "abc123"},
        )
        self.assertEqual(
            tts_sentence("Xin chào"),
            {"type": "tts", "state": "sentence_start", "text": "Xin chào"},
        )
        self.assertEqual(tts_stop(), {"type": "tts", "state": "stop"})
        self.assertEqual(error_event("Lỗi"), {"type": "error", "message": "Lỗi"})
        self.assertEqual(
            thinking_event("Đang tìm sách…"),
            {"type": "thinking", "detail": "Đang tìm sách…"},
        )

    def test_extract_search_books_caps_at_three(self) -> None:
        raw = {
            "totalMatches": 5,
            "books": [
                {"bookId": "1", "title": "A", "author": "X", "canGuide": True},
                {"bookId": "2", "title": "B", "author": "Y", "canGuide": True},
                {"bookId": "3", "title": "C", "author": "Z", "canGuide": False},
                {"bookId": "4", "title": "D", "author": "W", "canGuide": True},
            ],
        }
        events = extract_tool_events("search_books", {"query": "python"}, raw)
        self.assertEqual(len(events), 1)
        self.assertEqual(events[0]["type"], "tool_result")
        self.assertEqual(events[0]["tool"], "search_books")
        self.assertEqual(events[0]["totalMatches"], 5)
        self.assertEqual(len(events[0]["books"]), 3)

    def test_extract_guidance_started(self) -> None:
        raw = {
            "jobId": "job-1",
            "executionId": "exec-1",
            "guidanceKind": "BOOK_GUIDANCE",
            "startStatus": "ACCEPTED",
            "destinationId": "dest-1",
            "destinationName": "Kệ A1",
            "runtimeId": "rt-1",
        }
        events = extract_tool_events("start_book_guidance", {"bookId": "1"}, raw)
        self.assertEqual(len(events), 1)
        self.assertEqual(events[0]["type"], "guidance_started")
        self.assertEqual(events[0]["startStatus"], "ACCEPTED")


if __name__ == "__main__":
    unittest.main()
