import React, { useEffect, useState } from "react";
import { Link } from "react-router-dom";
import { supportService } from "../../services/api/supportService";

/** Shows a "Contact support" link only where the support feature is on (#656). */
export const SupportLink: React.FC<{ className?: string }> = ({ className = "" }) => {
  const [available, setAvailable] = useState(false);

  useEffect(() => {
    let active = true;
    supportService.listTickets().then(
      () => { if (active) setAvailable(true); },
      () => { if (active) setAvailable(false); },
    );
    return () => { active = false; };
  }, []);

  if (!available) return null;
  return (
    <p className={className}>
      Need help? <Link to="/support" className="font-semibold text-primary-700 hover:underline">Contact support</Link>
    </p>
  );
};
