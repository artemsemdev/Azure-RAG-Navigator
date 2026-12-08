from fastapi.testclient import TestClient

from rag_agent.main import create_app
from rag_agent.settings import Settings


def test_health_in_offline_mode() -> None:
    with TestClient(create_app(Settings(ragnav_mode="offline"))) as client:
        response = client.get("/health")

    assert response.status_code == 200
    assert response.json() == {"status": "healthy"}
