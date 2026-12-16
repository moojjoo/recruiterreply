"""Offline contracts. No AWS CLI calls or Terraform operations."""

import json
import unittest
from unittest.mock import patch

import verify
import verify_deployed


class SimulationTests(unittest.TestCase):
    def test_deployed_and_local_policies_use_distinct_apis(self):
        for subject, operation in ((verify.PROVISION, "simulate-principal-policy"),
                                   (verify.RECOVER, "simulate-principal-policy"),
                                   ("{}", "simulate-custom-policy")):
            with patch.object(verify, "aws", return_value={"EvaluationResults": []}) as cli:
                with self.assertRaises(ValueError):
                    verify.check(subject, ["s3:GetObject"], [verify.KEY], [])
                self.assertEqual(cli.call_args.args[:2], ("iam", operation))

    def test_context_types(self):
        entries = json.loads(verify.context_entries({
            "ec2:Encrypted": "true", "ec2:VolumeSize": "20",
            "ec2:AssociatePublicIpAddress": "false", "ec2:InstanceType": "t3.small",
            "dynamodb:LeadingKeys": ["one"],
        }))
        self.assertEqual([item["ContextKeyType"] for item in entries],
                         ["boolean", "numeric", "boolean", "string", "stringList"])

    def test_combined_launch_rejects_missing_or_denied_interface(self):
        def simulated(*args):
            self.assertEqual(args[:2], ("iam", "simulate-principal-policy"))
            resources = args[args.index("--resource-arns") + 1:args.index("--action-names")]
            self.assertEqual(len(resources), 6)
            decisions = [{"EvalResourceName": resource, "EvalResourceDecision": "allowed"}
                         for resource in resources]
            interface, = [d for d in decisions if ":network-interface/" in d["EvalResourceName"]]
            if outcome == "missing":
                decisions.remove(interface)
            else:
                interface["EvalResourceDecision"] = outcome
            return {"EvaluationResults": [{"EvalDecision": "allowed", "ResourceSpecificResults": decisions}]}

        with patch.object(verify, "aws", side_effect=AssertionError("unexpected AWS request")), \
                patch.object(verify_deployed, "verify_operators", return_value=0), \
                patch.object(verify_deployed, "verify_provisioning", return_value=0), \
                patch.object(verify_deployed, "check", return_value=1), \
                patch.object(verify_deployed, "aws", side_effect=simulated):
            for outcome in ("implicitDeny", "explicitDeny", "missing"):
                with self.assertRaisesRegex(SystemExit, "Combined launch"):
                    verify_deployed.matrix()
            outcome = "allowed"
            self.assertGreater(verify_deployed.matrix(), 0)


if __name__ == "__main__":
    unittest.main()
