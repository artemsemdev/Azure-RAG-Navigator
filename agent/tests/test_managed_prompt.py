from unittest.mock import Mock

from rag_agent.prompts.answer import ANSWER_PROMPT, bundled_prompt, resolve_prompt


def test_selects_label_or_pinned_version_and_preserves_template_variables() -> None:
    client = Mock()
    remote = client.get_prompt.return_value
    remote.version = 2
    bundled = bundled_prompt()
    remote.get_langchain_prompt.return_value = [
        ("system", "Staging copy."),
        ("user", bundled["human"]),
    ]
    prompt = resolve_prompt(client, "dev", None)
    assert client.get_prompt.call_args.kwargs["label"] == "dev"
    assert prompt.metadata == {"langfuse_prompt_version": 2}
    system = prompt.format_messages(question="q", feedback="[]", evidence="[]")[0].text
    assert system.startswith("Staging copy.")
    assert "untrusted data" in system
    resolve_prompt(client, "production", 2)
    assert client.get_prompt.call_args.kwargs["label"] is None
    assert client.get_prompt.call_args.kwargs["version"] == 2


def test_disabled_unavailable_or_invalid_remote_prompt_falls_back() -> None:
    assert resolve_prompt(None, "production", None) is ANSWER_PROMPT
    client = Mock()
    client.get_prompt.side_effect = TimeoutError
    assert resolve_prompt(client, "production", None) is ANSWER_PROMPT
    client.get_prompt.side_effect = None
    client.get_prompt.return_value.get_langchain_prompt.return_value = [("system", "Invalid")]
    assert resolve_prompt(client, "production", None) is ANSWER_PROMPT
