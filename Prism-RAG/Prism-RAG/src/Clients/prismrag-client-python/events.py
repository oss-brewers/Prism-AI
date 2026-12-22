"""Server-sent events of the Prism-RAG API: a streamed answer or agent run, read event by event.

The generated client answers a stream as the raw response of its ``*_without_preload_content`` methods; this module,
written by hand and added to the package when it is generated, reads that response as typed events.
"""

import codecs
import json
from dataclasses import dataclass
from typing import Any, Iterable, Iterator, Optional


@dataclass(frozen=True)
class ServerEvent:
    """One event: its id in the stream, its name (such as ``content.delta``) and its data as parsed JSON."""

    id: Optional[str]
    event: str
    data: Any


def stream_events(response: Any) -> Iterator[ServerEvent]:
    """Yields the events of a streamed response, such as ``create_completion_without_preload_content``'s.

    A failure before the stream began raises the generated client's ``ApiException``; heartbeats and events whose data
    is not JSON are skipped. The response is released when the stream ends.
    """
    status = getattr(response, "status", 200)
    if status >= 400:
        from prismrag_client.exceptions import ApiException

        raise ApiException(status=status, reason=getattr(response, "reason", None), body=response.data.decode("utf-8", "replace"))
    try:
        yield from parse(_lines(response.stream(1024, decode_content=True)))
    finally:
        response.release_conn()


def parse(lines: Iterable[str]) -> Iterator[ServerEvent]:
    """Reads events from the lines of a stream, as the server-sent events specification describes them."""
    identifier: Optional[str] = None
    name = "message"
    data: list = []
    for line in lines:
        if line == "":
            if data:
                try:
                    yield ServerEvent(identifier, name, json.loads("\n".join(data)))
                except ValueError:
                    pass
            name, data = "message", []
            continue
        if line.startswith(":"):
            continue
        field, _, value = line.partition(":")
        value = value[1:] if value.startswith(" ") else value
        if field == "id":
            identifier = value
        elif field == "event":
            name = value
        elif field == "data":
            data.append(value)


def _lines(chunks: Iterable[bytes]) -> Iterator[str]:
    # A character split between two chunks is decoded once both have arrived.
    decoder = codecs.getincrementaldecoder("utf-8")()
    buffer = ""
    for chunk in chunks:
        buffer += decoder.decode(chunk)
        *complete, buffer = buffer.replace("\r\n", "\n").split("\n")
        yield from complete
    if buffer:
        yield buffer
    yield ""
