import json
import re

from langchain_core.language_models.fake_chat_models import GenericFakeChatModel
from langchain_core.messages import BaseMessage
from pydantic import BaseModel


class OfflineChatModel(GenericFakeChatModel):
    def structured_reply[T: BaseModel](self, schema: type[T], messages: list[BaseMessage]) -> T:
        user_text = messages[-1].text
        payload: dict[str, object] = {}
        match schema.__name__:
            case "AnswerWithCitations":
                _, _, source_json = user_text.partition("\nEvidence (JSON): ")
                marker, separator, body = source_json.partition("\n")
                if separator and marker.startswith("RAG_DATA_"):
                    source_json = body.removesuffix(f"\n/{marker}")
                hits = json.loads(source_json or "[]")
                claims = []
                if hits:
                    hit = hits[0]
                    quote = hit["content"][:400]
                    claims = [
                        {
                            "text": quote,
                            "supports": [
                                {
                                    "chunk_id": hit["chunkId"],
                                    "source_id": hit["sourceId"],
                                    "quote": quote,
                                }
                            ],
                        }
                    ]
                payload = {"claims": claims}
            case "RewrittenQuery":
                question = json.loads(user_text)
                history = question.get("history", [])
                previous = next(
                    (
                        message["text"]
                        for message in reversed(history)
                        if message["role"] == "human"
                    ),
                    "",
                )
                payload = {"query": f"{previous} {question['question']}".strip()[:2000]}
            case "QueryPlan":
                query = json.loads(user_text)
                queries = re.split(r"\b(?:relate to|versus|and)\b", query, maxsplit=1, flags=re.I)
                payload = {"queries": [part.strip(" ?") for part in queries if part.strip(" ?")]}
            case "HypotheticalEvidence":
                payload = {"text": json.loads(user_text)}
            case "RoutingDecision":
                payload = {"intent": "knowledge_question"}
            case "DocumentGrade":
                payload = {"relevant": True, "reason": "Offline fixture"}
            case "Groundedness":
                payload = {"grounded": True, "unsupported_claims": []}
            case _:
                raise ValueError(f"No offline response is defined for {schema.__name__}.")
        return schema.model_validate(payload)
