import json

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
                hits = json.loads(source_json or "[]")
                claims = []
                if hits:
                    hit = hits[0]
                    claims = [{"text": hit["content"][:400], "chunk_ids": [hit["chunkId"]]}]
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
            case "RoutingDecision":
                payload = {"intent": "knowledge_question"}
            case "DocumentGrade":
                payload = {"relevant": True, "reason": "Offline fixture"}
            case "Groundedness":
                payload = {"grounded": True, "unsupported_claims": []}
            case _:
                raise ValueError(f"No offline response is defined for {schema.__name__}.")
        return schema.model_validate(payload)
