# Read only the Terraform test JSON stream. Emit no raw provider or plan data.
def expected:
  [
    "aws_vpc.dev", "aws_subnet.dev", "aws_security_group.dev", "aws_instance.dev",
    "aws_ebs_volume.dev_data", "aws_volume_attachment.dev_data",
    "aws_iam_role.host", "aws_iam_instance_profile.host", "aws_iam_role_policy.host",
    "aws_iam_policy.lifecycle", "aws_dynamodb_table.lifecycle",
    "aws_s3_bucket.backups", "aws_s3_bucket_policy.backups",
    "aws_s3_bucket_versioning.backups", "aws_s3_bucket_public_access_block.backups",
    "aws_s3_bucket_server_side_encryption_configuration.backups"
  ] | map(. + "[0]") + (["runtime", "migration", "bootstrap", "edge-signing", "proxy"]
    | map("aws_secretsmanager_secret.dev[" + tojson + "]"));

map(select(.type == "test_plan") | .test_plan) as $plans |
if length == 0 or .[-1].test_summary.status != "pass" or ($plans | length) != 1 then
  error("Expected one successful pilot plan")
else
  $plans[0] |
  if (.resource_changes | map(.address) | sort) != (expected | sort)
     or any(.resource_changes[]; .mode != "managed" or .change.actions != ["create"]
       or .change.before != null or .previous_address != null or .change.importing != null)
     or any([.resource_drift, .output_changes, .deferred_changes, .action_invocations][]; length != 0)
  then error("Unexpected pilot plan. Stop for review.")
  else "Pilot plan verified: \(.resource_changes | length) creates, no updates or deletes."
  end
end
