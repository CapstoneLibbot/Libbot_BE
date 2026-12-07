import re

_MARKDOWN_RE = re.compile(r"[*_`#]+")
_SENTENCE_END_RE = re.compile(r"(?<!\d)([.?!;\n]+)(?=\s|$)")


def clean_tts_text(text: str) -> str:
    """Strip markdown symbols and collapse excess whitespace for natural TTS."""
    cleaned = _MARKDOWN_RE.sub("", text)
    cleaned = re.sub(r"\s+", " ", cleaned)
    return cleaned.strip()


class SentenceChunker:
    """
    Buffers streamed LLM tokens and emits complete sentences as soon as a
    sentence boundary is reached, enabling low-latency Android TTS playback.
    """

    def __init__(self, min_chunk_chars: int = 32) -> None:
        self._buffer = ""
        self._min_chunk_chars = min_chunk_chars

    def push(self, delta: str) -> list[str]:
        if not delta:
            return []
        self._buffer += delta
        sentences: list[str] = []

        while True:
            match = _SENTENCE_END_RE.search(self._buffer)
            if not match:
                break
            end_idx = match.end()
            candidate = self._buffer[:end_idx]
            # Avoid splitting very short fragments like "1." unless it's a newline
            if len(candidate.strip()) < self._min_chunk_chars and "\n" not in candidate:
                next_match = _SENTENCE_END_RE.search(self._buffer, end_idx)
                if not next_match:
                    break
                end_idx = next_match.end()
                candidate = self._buffer[:end_idx]

            cleaned = clean_tts_text(candidate)
            self._buffer = self._buffer[end_idx:]
            if cleaned:
                sentences.append(cleaned)

        return sentences

    def flush(self) -> str | None:
        cleaned = clean_tts_text(self._buffer)
        self._buffer = ""
        return cleaned or None
