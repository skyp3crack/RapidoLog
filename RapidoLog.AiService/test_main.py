import asyncio
import os
import unittest
from types import SimpleNamespace
from unittest import mock

os.environ.setdefault("GEMINI_API_KEY", "test-key")  # the client is built at import; no call is made

import main

ANSWER = '{"street": "Blok A", "city": "Petaling Jaya", "postcode": "46150", "state": "Selangor"}'


class ModelSettingTests(unittest.TestCase):
    def model_used(self, setting):
        with mock.patch.dict(os.environ, {"GEMINI_MODEL": setting}), \
             mock.patch.object(main.client.models, "generate_content",
                               return_value=SimpleNamespace(text=ANSWER)) as call:
            result = asyncio.run(main.extract_address(main.AddressRequest(rawAddress="blok a")))
        self.assertEqual("46150", result.postcode)
        return call.call_args.kwargs["model"]

    def test_default_model(self):
        self.assertEqual(main.DEFAULT_MODEL, self.model_used(""))

    def test_model_can_be_changed_without_editing_code(self):
        self.assertEqual("some-newer-model", self.model_used("some-newer-model"))


if __name__ == "__main__":
    unittest.main()
