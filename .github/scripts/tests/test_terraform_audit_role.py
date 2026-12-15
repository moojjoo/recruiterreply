from pathlib import Path
import re
import unittest


ROLE = Path(__file__).resolve().parents[3] / "infra" / "aws" / "terraform" / "global" / "terraform_audit_role.tf"


def statement(text, sid):
    match = re.search(r'statement \{\s*sid\s*=\s*"%s"(.*?)\n  \}\n' % re.escape(sid), text, re.S)
    if not match:
        raise AssertionError(f"Missing statement {sid}")
    return match.group(1)


class AuditRoleTests(unittest.TestCase):
    def setUp(self):
        self.text = ROLE.read_text()

    def test_dev_application_pool_is_readable_without_client_secrets(self):
        body = statement(self.text, "ReadDevApplicationUserPoolMetadata")
        actions = set(re.findall(r'"(cognito-idp:[A-Za-z]+)"', body))
        self.assertEqual(actions, {
            "cognito-idp:DescribeUserPool",
            "cognito-idp:GetUserPoolMfaConfig",
            "cognito-idp:ListTagsForResource",
        })
        self.assertIn("local.terraform_audit_dev_application_user_pool_id", body)
        self.assertNotIn("*", re.sub(r"\$\{[^}]*\}", "", body.split("resources", 1)[1]))

    def test_dev_application_pool_is_not_in_the_client_read_allowlist(self):
        pool = re.search(r'terraform_audit_dev_application_user_pool_id\s*=\s*"([^"]+)"', self.text).group(1)
        allowlist = re.search(r"terraform_audit_private_user_pool_ids\s*=\s*\[(.*?)\]", self.text, re.S).group(1)
        self.assertNotIn(pool, allowlist)
        self.assertIn("cognito-idp:DescribeUserPoolClient", statement(self.text, "ReadPrivateUserPoolMetadata"))


if __name__ == "__main__":
    unittest.main()
