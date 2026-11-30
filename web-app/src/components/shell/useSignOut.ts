import { useNavigate } from "react-router-dom";
import { toast } from "@/components/ui/toast";
import { useSelectedElement } from "../../context/selection";
import { signOut } from "../../services/webSession";

/**
 * Returns a handler that signs out and goes home. This browser forgets the session at once;
 * when the server could not be told, the user hears that the session ends on its own soon.
 */
export function useSignOut(): () => void {
  const { setIsAuthenticated } = useSelectedElement();
  const navigate = useNavigate();
  return () => {
    const told = signOut();
    setIsAuthenticated(false);
    navigate("/");
    void told.then((ok) => {
      if (!ok)
        toast("Çıkış sunucuya iletilemedi", {
          tone: "warning",
          description: "Bu tarayıcıdaki oturum en geç 15 dakika içinde kendiliğinden kapanır.",
        });
    });
  };
}
