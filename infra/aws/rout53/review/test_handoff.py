import re
import unittest
from pathlib import Path

from check_handoff import OVERLAPS, RETAINED, check


# Verified address pairs from the two restored state inventories.
VERIFIED = {
    'aws_cloudfront_distribution.prod_frontend[0]':
        'module.frontend.aws_cloudfront_distribution.this["prod"]',
    'aws_cloudfront_origin_access_control.prod_frontend[0]':
        'module.frontend.aws_cloudfront_origin_access_control.this["prod"]',
    'aws_s3_bucket.prod_frontend[0]':
        'module.frontend.aws_s3_bucket.this["prod"]',
    'aws_s3_bucket_policy.prod_frontend[0]':
        'module.frontend.aws_s3_bucket_policy.this["prod"]',
    'aws_s3_bucket_ownership_controls.prod_frontend[0]':
        'module.frontend.aws_s3_bucket_ownership_controls.this["prod"]',
    'aws_s3_bucket_public_access_block.prod_frontend[0]':
        'module.frontend.aws_s3_bucket_public_access_block.this["prod"]',
    'aws_route53_record.prod_frontend_cert_validation["recruiterreply.com"]':
        'module.frontend.aws_route53_record.prod_frontend_cert_validation["recruiterreply.com"]',
    'aws_route53_record.prod_frontend_cert_validation["www.recruiterreply.com"]':
        'module.frontend.aws_route53_record.prod_frontend_cert_validation["www.recruiterreply.com"]',
}


def row(address, identity, action="no-op"):
    kind = address.split("[")[0].split(".")[-2]
    before = {"id": identity}
    if kind == "aws_route53_record":
        before.update(zone_id="zone", name=identity, type="CNAME", records=["validation"])
    return {"address": address, "mode": "managed", "type": kind,
            "change": {"actions": [action], "before": before}}


def pair():
    def plan():
        return dict(complete=True, errored=False, resource_changes=[], output_changes={})
    local, remote = plan(), plan()
    key = row('module.bff_sessions[0].aws_kms_key.sessions["test"]', "existing-key")
    key["type"] = "aws_kms_key"
    key["change"]["before"]["is_enabled"] = True
    alias = row('module.bff_sessions[0].aws_kms_alias.sessions["test"]', "existing-alias")
    alias["type"] = "aws_kms_alias"
    alias["change"]["before"].update(name="alias/recruiterreply-test-bff-sessions",
                                     target_key_id="existing-key")
    remote["resource_changes"].extend([key, alias])
    for source, target in VERIFIED.items():
        local["resource_changes"].append(row(source, source, "forget"))
        remote["resource_changes"].append(row(target, source))
    local["resource_changes"].extend(row(a, a) for a in RETAINED)
    return local, remote


class Handoff(unittest.TestCase):
    def test_retained_encryption(self):
        for index in (0, 1):
            with self.assertRaises(ValueError):
                plans = pair()
                plans[1]["resource_changes"].pop(index)
                check(*plans)
            with self.assertRaises(ValueError):
                plans = pair()
                plans[1]["resource_changes"][index]["change"]["actions"] = ["create"]
                check(*plans)
        for index, field, value in [(0, "is_enabled", False), (1, "target_key_id", "other")]:
            with self.assertRaises(ValueError):
                plans = pair()
                plans[1]["resource_changes"][index]["change"]["before"][field] = value
                check(*plans)

    def test_config(self):
        source = (Path(__file__).resolve().parents[1] / "route53.tf").read_text()
        blocks = re.findall(r"removed\s*{\s*from\s*=\s*(\S+)\s*lifecycle\s*{\s*destroy\s*=\s*false\s*}\s*}", source)
        self.assertEqual(len(blocks), 7)
        self.assertEqual(set(blocks), {a.split("[")[0] for a in OVERLAPS})

    def test_expected(self):
        self.assertEqual(VERIFIED, OVERLAPS)
        check(*pair())

    def test_plan_gates(self):
        for index in range(2):
            for field, value in dict(complete=False, errored=True, resource_drift=[{}],
                                     checks=[{"status": "unknown"}], deferred_changes=[{}],
                                     action_invocations=[{}],
                                     output_changes={"value": {"actions": ["update"]}}).items():
                with self.subTest(index=index, field=field), self.assertRaises(ValueError):
                    plans = pair()
                    plans[index][field] = value
                    check(*plans)

    def test_wrong_actions(self):
        for index, action in [(0, "delete"), (0, "no-op"), (1, "update"), (1, "forget")]:
            with self.assertRaises(ValueError):
                plans = pair()
                plans[index]["resource_changes"][0]["change"]["actions"] = [action]
                check(*plans)

    def test_missing_or_duplicate(self):
        for index in range(2):
            for duplicate in (False, True):
                with self.assertRaises(ValueError):
                    plans = pair()
                    rows = plans[index]["resource_changes"]
                    if duplicate:
                        rows.append(rows[0])
                    else:
                        rows.pop()
                    check(*plans)

    def test_identity_and_dns(self):
        for field in ("id", "zone_id", "type", "name", "records"):
            with self.assertRaises(ValueError):
                plans = pair()
                plans[1]["resource_changes"][-1]["change"]["before"][field] = "different"
                check(*plans)
